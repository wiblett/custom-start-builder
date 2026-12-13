// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    static readonly Dictionary<string,string> Slots=new(){
        {"head","Head"},{"armour","Body"},{"shirt","Shirt"},{"legs","Legs"},{"boots","Feet"},
        {"back","Back"},{"hip","Hip"},{BagSlot,"Backpacks"}
    };
    // gamedata.base's slot-9 reference template. Match the record, never
    // its translated label, icon availability or the item's display name.
    const string ReferenceArmour="REFERENCEARMOUR";
    const string BagSlot = "backpack_attach";
    sealed record Pack(string Id, string Label,string Slot,string Group="",Grade Quality=null);
    sealed record Swap(CharacterId Member, ItemFactory Factory, Pack Choice);
    static readonly ConditionalWeakTable<World,StartBatch> committed = new();

    // Only the audited base hair meshes qualify. A mod repurposing one of
    // these records for real gear should keep its picker entry.
    static readonly ConditionalWeakTable<Meitou.Data.GameDatabase,HashSet<string>> hairParts=new();
    static HashSet<string> CatalogExclusions(Meitou.Data.GameDatabase db)
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (n,id) in new[]{(21,"2711-clothes_v2.mod"),(22,"2712-clothes_v2.mod"),(23,"2713-clothes_v2.mod")})
        {
            var r=db.Find(id);
            if(r==null || r.Type!=FcsRecordType.Armour || r.DefinedBy!="gamedata.base" ||
               r.GetInt("slot")!=InventoryCommands.SectionSlot("head") || r.ModifiedBy.Count!=0) continue;
            bool HairMesh(string key,string sex)=>r.Filenames.TryGetValue(key,out var path) &&
                path.Replace('\\','/').EndsWith($"/character/hair/meshes/Haircut_{sex}{n}_attachment.mesh",StringComparison.OrdinalIgnoreCase);
            if(HairMesh("mesh","Male") && HairMesh("mesh female","Female") &&
                r.GetReferences("material").Any(m=>m.TargetStringId=="2714-D-clothes_v2.mod"))
                result.Add(id);
        }
        // Auto-generated .TECH.1 blueprint scaffolding exists even for unused
        // armour. Any independent use warrants keeping the record available.
        foreach(var record in db.Records.Values)
        {
            if(result.Count==0) break;
            foreach(var key in record.ReferenceLists)
            foreach(var link in record.GetReferences(key))
            {
                if(!result.Contains(link.TargetStringId)) continue;
                if(record.Type==FcsRecordType.Research && key=="enable armour" &&
                    record.StringId==link.TargetStringId+".TECH.1") continue;
                result.Remove(link.TargetStringId);
            }
        }
        return result;
    }
    static bool HairPart(Meitou.Data.GameDatabase db,string id)=>hairParts.GetValue(db,CatalogExclusions).Contains(id);

    static bool Guarded(Inventory inv,string slot,ItemInstance old) =>
        inv==null || old?.IsLocked==true || old?.Contents?.Items.Count>0 ||
        (slot is "back" or "hip" && inv.Items.Count(x=>x.Section==slot)>1);

    static bool SlotFits(string slot,ItemInstance item)
    {
        if(item==null || item.Record==ReferenceArmour) return false;
        if(slot is "back" or "hip")
        {
            var (w,h)=InventoryCommands.SectionSize(slot);
            if(item.Width>w || item.Height>h) return false;
        }
        else if(slot==BagSlot ? item.Contents==null || item.AttachSlot!=12 : item.EquipmentSection!=slot) return false;
        return string.IsNullOrEmpty(InventoryCommands.SlotRefusal(slot,item,true));
    }

    // Recheck the actual wearer before removing any staged inventory item.
    static bool Eligible(CharacterCold wearer,Inventory inv,string slot,ItemInstance item,ItemInstance old) =>
        wearer.IsPlayer && !Guarded(inv,slot,old) && SlotFits(slot,item) &&
        !InventoryCommands.SectionClosedFor(wearer,slot,item) &&
        item.WearableBy(WearAsks.Of(wearer,item.Record,slot));

    // Undo snapshots contain only edited slots. The world stays unchanged until creation ends.
    sealed partial class Picker
    {
        readonly World world;
        readonly Target target;
        readonly Dictionary<CharacterId,CharacterCold> previews=new();
        Dictionary<(CharacterId,string),Swap> pending = new();
        readonly HashSet<CharacterId> selected = new();
        CharacterId focusId;
        public int Focused=>Array.IndexOf(target.Members,focusId);

        // The roster viewport is independent of the filtered item list.
        public Meitou.Data.Ui.UiRect RosterBounds,RosterTrack,RosterThumb;
        public int FirstRow,RowCount;
        public int RosterLimit=>Math.Max(0,target.Members.Length-RowCount);
        public float RosterGrab,RosterFraction;
        public bool DragRoster;
        public void ScrollRows(int delta)
        {
            DragRoster=false;
            FirstRow=Math.Clamp(FirstRow+delta,0,RosterLimit);
        }
        public void MoveRoster(float y)
        {
            float travel=RosterTrack.Height-RosterThumb.Height;
            if(travel<=0) return;
            RosterFraction=Math.Clamp((y-RosterTrack.Y-RosterGrab)/travel,0,1);
            FirstRow=(int)Math.Round(RosterLimit*RosterFraction);
        }
        public Meitou.Data.GameDatabase Database=>target.Items.Db;
        public string IconMetal {get;}
        public int Revision;
        public Meitou.Data.Ui.UiRect Stage;
        public float? RotationX;
        public int Checks=>selected.Count;
        IEnumerable<int> Targets=>Single || Checks==0?new[]{Focused}:Enumerable.Range(0,target.Members.Length).Where(Checked);
        public int Count => Math.Max(1,Checks);
        public string Record(int i,string slot)=>pending.TryGetValue((Id(i),slot),out var change)
            ?change.Choice.Id:world.Characters.Cold(Id(i).Slot).Inventory?.Items.FirstOrDefault(x=>x.Section==slot && (slot!="head" || !HairPart(Database,x.Record)))?.Record;
        public Meitou.Data.Ui.UiRect Track,Thumb;
        public bool Dragging;
        public float Grab, DragFraction;
        public int Limit=>Math.Max(0,RowTotal-Visible);
        public void Drag(float y)
        {
            float travel=Track.Height-Thumb.Height;
            if(travel<=0) return;
            DragFraction=Math.Clamp((y-Track.Y-Grab)/travel,0,1);
            Offset=(int)Math.Round(Limit*DragFraction);
        }
        public int Queued => pending.Count;
        public bool Checked(int index) => selected.Contains(Id(index));
        public Pack QueuedFor(int index) => pending.GetValueOrDefault((target.Members[index],Slot))?.Choice;
        public Swap[] Snapshot() => pending.Values.ToArray();
        public Pack HeadChange(CharacterId id)=>pending.GetValueOrDefault((id,"head"))?.Choice;
        public IEnumerable<Swap> Outfit(CharacterId id)
        {
            foreach(var slot in Slots.Keys)
                if(pending.TryGetValue((id,slot),out var change)) yield return change;
        }
        readonly Stack<(Dictionary<(CharacterId,string),Swap>,Dictionary<(CharacterId,string),int>)> history=new();
        void SaveUndo()=>history.Push((new(pending),new(counts)));
        public bool CanUndo=>history.Count>0;
        public CharacterId Id(int index)=>target.Members[index];
        public int Offset,Visible;
        public Meitou.Data.Ui.UiRect ListBounds;
        public Pack Equipped(int index,string slot)
        {
            if(pending.TryGetValue((Id(index),slot),out var swap)) return swap.Choice;
            var id=Record(index,slot);
            if(id==null) return new Pack(null,"None",slot);
            var item=world.Characters.Cold(Id(index).Slot).Inventory.Items.First(i=>i.Section==slot && i.Record==id);
            var grade=Grades(id).FirstOrDefault(q=>q.Model!=null
                ? q.Model==item.MaterialId && q.Maker==item.CompanyId
                : q.Level==item.Level);
            return new Pack(id,item.Name,slot,Quality:grade);
        }
        public string Loadout(int index,string slot)=>pending.GetValueOrDefault((Id(index),slot))?.Choice.Label
            ??world.Characters.Cold(Id(index).Slot).Inventory?.Items.FirstOrDefault(x=>x.Section==slot && (slot!="head" || !HairPart(Database,x.Record)))?.Name??"None";
        public string GroupValue(string slot)=>Count==0?"-":Targets.Select(i=>Loadout(i,slot)).Distinct().Count()==1
            ?Loadout(Targets.First(),slot):"Mixed";
        public void Focus(int index){if((uint)index>=target.Members.Length) return; focusId=Id(index);Refresh();}
        public void Scroll(int n)=>Offset=Math.Clamp(Offset+n,0,Math.Max(0,RowTotal-Visible));
        public string Slot="armour";
        public string ArmorSlot="armour";
        public Pack Inspected;
        public bool InspectFailed;
        public bool Armor=>!Single && !Weapons && Slot!=BagSlot;
        public string Feedback="";
        public bool Weapons=>!Single && (Slot=="back" || Slot=="hip");
        
        public string Query="";
        public string Filter="All types";
        public string[] Groups;
        public void Open(string slot)
        {
            Supplies=slot=="supplies";
            StatsTab=slot=="stats";
            if(Single){ Query=""; Refresh(); return; }
            if(!Slots.ContainsKey(slot)) return;
            Slot=slot;
            if(Armor) ArmorSlot=slot;
            Query="";
            Refresh();
        }
        public void Search(string value){ Query=value??""; Refresh(); }
        public void Cycle()
        {
            Filter=Groups[(Array.IndexOf(Groups,Filter)+1)%Groups.Length];
            Refresh();
        }
        public Pack[] Options { get; private set; } = Array.Empty<Pack>();
        
        readonly Dictionary<string,int[]> fitting=new();
        string picked;
        public string SelectedId
        {
            get
            {
                if(Single) return null;
                if(picked!=null) return picked;
                var first=Record(Targets.First(),Slot);
                return first!=null && Targets.All(i=>Record(i,Slot)==first)?first:null;
            }
        }
        public string FitText(string id)=>id!=null && fitting.TryGetValue(id,out var members)
            ? $"Fits {members.Length} of {Checks}" : "";
        public bool AllProtected {get;private set;}
        public bool Protected { get; private set; }
        

        public Picker(World world,Target target,Dictionary<CharacterId,CharacterDraft> drafts)
        {
            this.world=world;
            this.target=target;
            // Mesh-only weapons need a surface texture. This choice is visual only.
            IconMetal=Database.OfType(FcsRecordType.MaterialSpecsWeapon)
                .Where(m=>m.Filenames.TryGetValue("texture map",out var path) && !string.IsNullOrWhiteSpace(path))
                .OrderByDescending(m=>m.Name=="Rusted Junk").FirstOrDefault()?.StringId??"";
            // The editor may still have race changes waiting for its next tick.
            foreach(var id in target.Members)
            {
                var current=world.Characters.Cold(id.Slot);
                if(drafts.TryGetValue(id,out var draft) && draft.Race!=null)
                {
                    // Preserve all WearAsk identity fields while the editor race is pending.
                    var preview=(CharacterCold)AccessTools.Method(typeof(object),"MemberwiseClone").Invoke(current,null);
                    preview.Race=Meitou.Data.Gameplay.Bodies.RaceData.From(draft.Race,target.Items.Db);
                    previews[id]=preview;
                }
            }
            Groups=new[]{"All types"}.Concat(WeaponsData().Select(r=>Category(r)).Distinct().OrderBy(x=>x)).ToArray();
        }

        ItemInstance Current(int index) =>
            world.Characters.Cold(target.Members[index].Slot).Inventory?.Items.FirstOrDefault(x=>x.Section==Slot && (Slot!="head" || !HairPart(Database,x.Record)));

        public void Toggle(int index)
        {
            if((uint)index>=target.Members.Length) return;
            if(Single) return;
            if(!selected.Add(Id(index))) selected.Remove(Id(index));
            Refresh();
        }

        public void ToggleAll()
        {
            if(Single) return;
            if(Checks==target.Members.Length) selected.Clear();
            else selected.UnionWith(target.Members);
            Refresh();
        }

        static string Category(Meitou.Data.GameRecord r)
        {
            if(r.Type==FcsRecordType.Crossbow) return "Crossbows";
            if(!r.Ints.TryGetValue("skill category",out var n)) return null;
            var type=(WeaponCategory)n;
            return type is WeaponCategory.Unarmed or WeaponCategory.Turret or WeaponCategory.AttackNull
                || !Enum.IsDefined(type) ? null : type.ToString();
        }
        IEnumerable<Meitou.Data.GameRecord> WeaponsData()=>target.Items.Db.OfType(FcsRecordType.Weapon)
            .Concat(target.Items.Db.OfType(FcsRecordType.Crossbow)).Where(r=>Category(r)!=null);
        bool CanEquip(int index,ItemInstance item)
        {
            var id=Id(index);
            var wearer=world.Characters.Cold(id.Slot);
            return Eligible(previews.GetValueOrDefault(id,wearer),wearer.Inventory,Slot,item,Current(index));
        }

        void Refresh()
        {
            CloseGrades(); Offset=0; Sliding=null; Dragging=false; Inspected=null;
            Feedback=""; picked=null; fitting.Clear();
            Options=Array.Empty<Pack>();
            if(StatsTab){ StatRows(); return; }
            if(Supplies){ SupplyRows(); return; }
            var targets=Targets.ToArray();
            int guarded=targets.Count(i=>Guarded(world.Characters.Cold(Id(i).Slot).Inventory,Slot,Current(i)));
            Protected=guarded>0; // Clear remains all-or-nothing.
            AllProtected=guarded==targets.Length;
            if(AllProtected) return;
            var choices=new List<Pack>();
            var records=Weapons?WeaponsData():target.Items.Db.OfType(Slot==BagSlot?FcsRecordType.Container:FcsRecordType.Armour);
            foreach(var record in records)
            {
                if(record.StringId==ReferenceArmour) continue;
                if(Slot=="head" && HairPart(Database,record.StringId)) continue;
                string group=Weapons?Category(record):"";
                if(Weapons && Filter!="All types" && Filter!=group) continue;
                var item=target.Items.Create(record.StringId,1);
                if(item==null || string.IsNullOrWhiteSpace(item.Name)) continue;
                if(!item.Name.Contains(Query,StringComparison.OrdinalIgnoreCase)) continue;
                if(!SlotFits(Slot,item)) continue;
                var members=targets.Where(i=>CanEquip(i,item)).ToArray();
                if(members.Length==0) continue;
                fitting[record.StringId]=members;
                choices.Add(new Pack(record.StringId,item.Name,Slot,group));
            }
            Options=choices.OrderBy(c=>c.Label,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        public void Choose(int index,string[] names)
        {
            if(PickingGrade) return;
            if(Single || (index==-1 && Protected) || index < -1 || index>=Options.Length) return;
            var choice=index<0?new Pack(null,"None",Slot):Options[index];
            if(choice.Id==ReferenceArmour || choice.Slot!=Slot || (index>=0 && choice.Id==null)) return;
            if(Weapons) Inspected=index<0?null:choice;
            var members=Targets.ToArray();
            if(choice.Id!=null)
            {
                var item=target.Items.Create(choice.Id,1);
                if(item==null) return;
                members=members.Where(i=>CanEquip(i,item)).ToArray();
                if(members.Length==0){ Refresh(); return; }
                fitting[choice.Id]=members;
            }
            picked=Checks>0?choice.Id:null;
            var changed=members.Where(i=>Record(i,Slot)!=choice.Id).ToArray();
            Feedback=picked==null ? (changed.Length==0?"Already equipped":"") :
                $"{changed.Length} queued · {Checks-members.Length} incompatible"+
                (members.Length==changed.Length?"":$" · {members.Length-changed.Length} unchanged");
            if(changed.Length==0) return;
            SaveUndo(); Revision++;
            foreach(int i in changed)
            {
                var key=(Id(i),Slot);
                if(choice.Id==Current(i)?.Record) pending.Remove(key);
                else pending[key]=new Swap(Id(i),target.Items,choice);
            }
        }
        public void Undo()
        {
            if(!history.TryPop(out var previous)) return;
            (pending,counts)=previous; Revision++; picked=null;
            if(PickingGrade) Refresh();
            if(Supplies) SupplyRows();

            Feedback="Last change undone";
        }
    }

    // Consume once, even if the client repeats its resume callback.
    static void EquipAfterCreation(World __0,object __1)
    {
        if(!committed.TryGetValue(__0,out var batch) || !committed.Remove(__0)) return;
        ApplyBatch(__0,__1,batch);
    }

    // TryEquip auto-picks the first free weapon section. Use an explicit
    // native move so a hip choice cannot land on an empty back instead.
    static bool EquipWeapon(Inventory inv,ItemInstance item,string section,CharacterCold wearer)
    {
        if(inv.Items.Any(x=>x.Section==section)) return false;
        item.Section="main";
        item.X=item.Y=0;
        var token=new InventoryItemToken(inv.Items.Count,item.Record,item.Section,0,0,item.Quantity,item.Quality)
            {ModTag=item.ModTag,Tags=item.Tags};
        inv.Items.Add(item);
        return InventoryCommands.Move(inv,token,section,0,0,wearer);
    }

    static void ApplyGrade(ItemInstance item,Grade quality)
    {
        if(quality is {} grade)
        {
            // The native fighter rebuild reads Level, CompanyId and MaterialId.
            item.Level=grade.Level;
            if(grade.Maker!=null)
            {
                item.CompanyId=grade.Maker;
                item.MaterialId=grade.Model;
            }
        }
    }

    static bool StageGear(CharacterCold wearer,Inventory inv,Swap swap)
    {
        if(swap.Choice.Id==ReferenceArmour) return false;
        string section=swap.Choice.Slot;
        var old=inv?.Items.FirstOrDefault(x=>x.Section==section && (section!="head" || !HairPart(swap.Factory.Db,x.Record)));
        bool clear=swap.Choice.Id==null;
        var item=clear?null:swap.Factory.Create(swap.Choice.Id,1);
        if(clear ? inv==null || !wearer.IsPlayer || old?.IsLocked==true || old?.Contents?.Items.Count>0
                 : !Eligible(wearer,inv,section,item,old)) return false;
        ApplyGrade(item,swap.Choice.Quality);
        if(old!=null) inv.Items.Remove(old);
        if(clear) return true;
        bool ok=section==BagSlot ? InventoryCommands.TryWearBag(inv,item,wearer) && inv.Backpack==item
            : section is "back" or "hip" ? EquipWeapon(inv,item,section,wearer)
            : InventoryCommands.TryEquip(inv,item,wearer);
        return ok && item.Section==section;
    }
}










