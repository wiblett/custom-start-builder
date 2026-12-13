// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using HarmonyLib;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    sealed record Supply(string Id,string Label,int Count,int Area);
    sealed record Delivery(CharacterId Member,ItemFactory Factory,Supply[] Lines);
    sealed record StartBatch(Swap[] Gear,Delivery[] Supplies,StatChange[] Stats);

    // Both validation and final placement operate on private inventory copies.
    // Place large items first to reduce fragmentation. Let Add handle stacks.
    static string Place(CharacterCold person,Inventory inventory,Delivery request)
    {
        foreach(var line in request.Lines)
        {
            int Total()=>inventory.All().Where(x=>x.Record==line.Id).Sum(x=>x.Quantity);
            int expected=Total()+line.Count;
            for(int n=0;n<line.Count;n++)
            {
                var item=request.Factory.Create(line.Id,1);
                if(item==null || !inventory.Add(item,InventoryCommands.MainClosed(person))) return line.Label;
            }
            if(Total()!=expected) return line.Label;
        }
        return null;
    }

    static void ApplyBatch(World world,object assembly,StartBatch batch)
    {
        var staged=new Dictionary<CharacterId,(CharacterCold Person,Inventory Before,Inventory After)>();
        var refresh=AccessTools.Method(assembly.GetType(),"RefreshEquipment");
        var changed=batch.Gear.Select(x=>x.Member).Distinct().ToArray();
        var before=new List<Action>();
        bool publishing=false;
        try
        {
            foreach(var id in changed.Concat(batch.Supplies.Select(x=>x.Member)).Distinct())
            {
                if(!world.Characters.IsAlive(id)) throw new InvalidOperationException("Squad member unavailable");
                var person=world.Characters.Cold(id.Slot);
                if(!person.IsPlayer || person.Inventory==null) throw new InvalidOperationException(person.Name);
                staged[id]=(person,person.Inventory,person.Inventory.Copy());
            }
            foreach(var swap in batch.Gear)
            {
                var entry=staged[swap.Member];
                if(!StageGear(entry.Person,entry.After,swap))
                    throw new InvalidOperationException(entry.Person.Name+" / "+swap.Choice.Label);
            }
            foreach(var request in batch.Supplies)
            {
                var entry=staged[request.Member];
                var failed=Place(entry.Person,entry.After,request);
                if(failed!=null) throw new InvalidOperationException(entry.Person.Name+" / "+failed);
            }
            publishing=true;
            foreach(var entry in staged.Values) entry.Person.Inventory=entry.After;
            foreach(var id in changed) refresh.Invoke(assembly,new object[]{staged[id].Person});
            // Native creation and equipment rebuilds have finished. Only change stored levels.
            foreach(var edit in batch.Stats)
            {
                if(!world.Characters.IsAlive(edit.Member)) throw new InvalidOperationException("Missing member");
                var who=world.Characters.Cold(edit.Member.Slot);
                if(!who.IsPlayer) throw new InvalidOperationException(who.Name);
                var stats=who.Stats;
                var original=stats.Stored(edit.Skill);
                before.Add(()=>stats[edit.Skill]=original);
                stats[edit.Skill]=edit.Value;
                if(stats.Stored(edit.Skill)!=edit.Value) throw new InvalidOperationException(who.Name+" / "+edit.Skill);
            }
        }
        catch(Exception error)
        {
            foreach(var restore in before) restore();
            if(publishing)
            {
                foreach(var entry in staged.Values) entry.Person.Inventory=entry.Before;
                foreach(var id in changed)
                    try { refresh.Invoke(assembly,new object[]{staged[id].Person}); }
                    catch(Exception rollback){log(rollback.GetBaseException().Message);}
            }
            var message="No custom gear, supplies or stats applied. "+error.GetBaseException().Message;
            log(message);
            world.Post(message);
        }
    }

    sealed partial class Picker
    {
        public readonly Dictionary<string,float> IconRatios=new();
        public bool Supplies;
        public string SupplyGroup="Food";
        public bool Assigned;
        public int Blocked=-1;
        public string Problem;
        Dictionary<(CharacterId,string),int> counts=new();
        Pack[] catalog;
        public int Quantity(string id)=>counts.GetValueOrDefault((Id(Focused),id));
        public int TotalAssigned=>counts.Where(p=>p.Key.Item1==Id(Focused)).Sum(p=>p.Value);
        IEnumerable<Pack> SupplyCatalog()
        {
            foreach(var record in Database.OfType(FcsRecordType.Item))
            {
                if(string.IsNullOrWhiteSpace(record.Name)||record.Name.StartsWith("_")) continue;
                var item=target.Items.Create(record.StringId,1);
                if(item==null || item.Width<=0 || item.Height<=0) continue;
                // Use the original FCS function: ItemFactory normalizes building inputs to 0.
                var group=record.GetInt("item function") switch {
                    7=>"Materials",1 or 2 or 12=>"Medical",_ when item.IsFood=>"Food",
                    // Steel bars and Electrical Components have function 0 in base Kenshi.
                    0 when record.StringId is "579-gamedata.base" or "42164-gamedata.base"=>"Materials",
                    _=>null
                };
                if(group!=null) yield return new Pack(record.StringId,item.Name,"supplies",group);
            }
        }
        void SupplyRows()
        {
            catalog??=SupplyCatalog().OrderBy(x=>x.Label,StringComparer.CurrentCultureIgnoreCase).ToArray();
            var q=Query.Trim();
            Options=catalog.Where(x=>Assigned?Quantity(x.Id)>0:x.Group==SupplyGroup)
                .Where(x=>x.Label.Contains(q,StringComparison.OrdinalIgnoreCase) ||
                    (x.Group=="Materials" && (x.Label+"s").Equals(q,StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        public void Category(string group)
        {
            Assigned=group=="Assigned";
            if(!Assigned) SupplyGroup=group;
            Query="";
            Refresh();
        }
        public void Adjust(int index,int delta)
        {
            if(!Supplies || (uint)index>=Options.Length || (Blocked==Focused && delta>0)) return;
            var opt=Options[index];
            int amount=Quantity(opt.Id)+delta;
            if(amount<0) return;
            SaveUndo();
            var key=(Id(Focused),opt.Id);
            if(amount==0) counts.Remove(key);
            else counts[key]=amount;
            if(Assigned) SupplyRows();
            ValidateSupplies();
        }
        Delivery[] Requests()=>counts.GroupBy(pair=>pair.Key.Item1).Select(group=>
            new Delivery(group.Key,target.Items,group.Select(pair=>{
                var item=target.Items.Create(pair.Key.Item2,1);
                return new Supply(pair.Key.Item2,item.Name,pair.Value,item.Width*item.Height);
            }).OrderByDescending(x=>x.Area).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray())).ToArray();
        public StartBatch Batch()=>new(Snapshot(),Requests(),Changes());
        public bool ValidateSupplies()
        {
            Blocked=-1;
            Problem=null;
            foreach(var request in Requests())
            {
                var person=world.Characters.Cold(request.Member.Slot);
                var inv=person.Inventory?.Copy();
                var bag=pending.GetValueOrDefault((request.Member,BagSlot));
                Problem=inv==null || (bag!=null && !StageGear(person,inv,bag))
                    ?request.Lines[0].Label:Place(person,inv,request);
                if(Problem==null) continue;
                Blocked=Array.IndexOf(target.Members,request.Member);
                return false;
            }
            return true;
        }
    }
}


