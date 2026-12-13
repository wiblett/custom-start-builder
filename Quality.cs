// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using Meitou.Data.Ui;
using HarmonyLib;
using Meitou.Game.Ui;
using Meitou.Simulation;
using System.Numerics;
using System.Linq;
using System.Collections.Generic;
using Meitou.Data.Fcs;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    sealed record Grade(string Label,int Level,string Maker=null,string Model=null);

    // Use the same snapshot, line builder and placement as the inventory.
    static object NativeItemLines(ItemInstance item)
    {
        var runtime=Part("TooltipRuntime");
        var lines=AccessTools.Method(runtime.GetType(),"ItemLines");
        var tipType=lines.GetParameters()[0].ParameterType;
        var of=tipType.GetMethods().Single(m=>m.Name=="Of" && m.GetParameters().Length==3);
        var tip=of.Invoke(null,new object[]{InventoryItemView.Of(-1,item),null,null});
        return lines.Invoke(runtime,new[]{tip});
    }
    static void GearTooltip(Picker p,Pack row,List<UiControl> controls,Vector2 mouse)
    {
        if(p.Hover!=row || p.HoverRevision!=p.Revision)
        {
            p.Hover=row; p.HoverRevision=p.Revision;
            p.HoverSince=Environment.TickCount64;
            p.TipLines=null;
        }
        if(row==null || p.SkipTips || Environment.TickCount64-p.HoverSince<450) return;
        var painter=AccessTools.Field(player.GetType(),"UiPainter").GetValue(player);
        if(painter==null) return;
        try
        {
            if(p.TipLines==null)
            {
                var item=p.HoverItem(row);
                if(item==null) return;
                p.TipLines=NativeItemLines(item);
            }
            var runtime=Part("TooltipRuntime");
            var tooltip=new List<UiControl>();
            AccessTools.Method(runtime.GetType(),"PlaceTooltip").Invoke(runtime,new object[]{
                tooltip,painter,p.TipLines,TooltipKind.Inventory,null,"BuilderTip",mouse,null});
            controls.AddRange(tooltip);
        }
        catch(Exception ex)
        {
            p.SkipTips=true;
            log("Inventory tooltip unavailable: "+ex.GetBaseException().Message);
        }
    }

    sealed partial class Picker
    {
        readonly Dictionary<string,Grade[]> gradeCache=new();
        public Pack Hover;
        public int HoverRevision;
        public long HoverSince;
        public object TipLines;
        public bool SkipTips;
        public bool PickingGrade {get;private set;}

        IEnumerable<Grade> ReadGrades(string id)
        {
            var record=Database.Find(id);
            var combat=target.Combat;
            if(record?.Type==FcsRecordType.Weapon)
            {
                if(combat.Weapon(id)==null) yield break;
                // Only pair models with the manufacturer's actual weapon types.
                foreach(var maker in Database.OfType(FcsRecordType.WeaponManufacturer))
                {
                    if(!maker.GetReferences("weapon types").Any(r=>r.TargetStringId==id && r.Values.Value0>0)) continue;
                    var company=combat.Manufacturer(maker.StringId);
                    if(company==null || company.StringId!=maker.StringId) continue;
                    foreach(var entry in company.Models)
                    {
                        if(entry.Chance<=0 || entry.Level<=0) continue;
                        var material=combat.WeaponMaterial(entry.ModelStringId);
                        if(material==null || material.StringId!=entry.ModelStringId) continue;
                        yield return new Grade(material.Name+" / "+company.Name,entry.Level,maker.StringId,entry.ModelStringId);
                    }
                }
                yield break;
            }
            var armour=record?.Type==FcsRecordType.Armour?combat.Armour(id):null;
            var bow=record?.Type==FcsRecordType.Crossbow?combat.Crossbow(id):null;
            if(armour==null && bow==null) yield break;
            var seen=new HashSet<Meitou.Data.Gameplay.Combat.CrossbowStats>();
            for(int j=0;j<ArmourTooltip.GradeNames.Length;j++)
            {
                float quality=ArmourPiece.QualityOfGrade(j);
                int level=(int)Math.Round(quality*100);
                if(armour!=null && (!ArmourPiece.Graded(armour,level) || !ArmourTooltip.ShowsGrade(armour,level))) continue;
                if(bow!=null)
                {
                    if(bow.At(0,combat.Constants,1).Equals(bow.At(1,combat.Constants,1))) yield break;
                    if(!seen.Add(bow.At(quality,combat.Constants,1))) continue;
                }
                yield return new Grade(ArmourTooltip.GradeNames[j],level);
            }
        }

        IEnumerable<int> GradeTargets(string id)=>fitting.TryGetValue(id,out var members)?members:Targets;
        string CommonRecord()=>Single || Slot==BagSlot || AllProtected ? null : SelectedId;
        Grade[] Grades(string id)
        {
            if(id==null || id==ReferenceArmour) return Array.Empty<Grade>();
            if(!gradeCache.TryGetValue(id,out var list))
                gradeCache[id]=list=ReadGrades(id).Distinct().OrderBy(g=>g.Level).ThenBy(g=>g.Label).ToArray();
            return list;
        }
        public (string label,bool enabled) GradeControl()
        {

            var id=CommonRecord();
            if(id==null) return ("—",false);
            if(Grades(id).Length==0) return ("Fixed",false);
            var active=GradeTargets(id).Select(i=>QueuedFor(i)?.Quality).Distinct().Take(2).ToArray();
            return (active.Length>1?"Mixed":active.FirstOrDefault()?.Label??"Default",true);
        }
        public Pack[] GradeOptions=Array.Empty<Pack>();
        public int GradeOffset,GradeVisible;
        public UiRect GradeMenu;
        public void ScrollGrades(int amount)=>GradeOffset=Math.Clamp(GradeOffset+amount,0,Math.Max(0,GradeOptions.Length-GradeVisible));
        public void CloseGrades()
        {
            Hover=null; TipLines=null;
            PickingGrade=false;
            GradeOptions=Array.Empty<Pack>();
            GradeOffset=0;
            GradeMenu=default;
        }
        public void ToggleGrades()
        {
            if(PickingGrade){CloseGrades();return;}
            var id=CommonRecord();
            var choices=Grades(id);
            if(choices.Length==0) return;
            PickingGrade=true;
            GradeOffset=0; Dragging=false; GradeMenu=default;
            GradeOptions=new[]{new Pack(id,"Default",Slot)}.Concat(choices.Select(g=>new Pack(id,g.Label,Slot,Quality:g))).ToArray();
        }
        public ItemInstance HoverItem(Pack row)
        {
            var item=target.Items.Create(row.Id,1);
            if(item==null) return null;
            Grade grade=row.Quality;
            if(!PickingGrade && SelectedId==row.Id)
            {
                var grades=GradeTargets(row.Id).Select(i=>QueuedFor(i)?.Quality).Distinct().Take(2).ToArray();
                if(grades.Length>1) return null;
                grade=grades[0];
                if(grade==null && Current(GradeTargets(row.Id).First()) is {} existing && existing.Record==row.Id)
                    return existing;
            }
            ApplyGrade(item,grade);
            return item;
        }
        public void SelectGrade(int index)
        {
            if(!PickingGrade || (uint)index>=GradeOptions.Length) return;
            var option=GradeOptions[index];
            var id=CommonRecord();
            if(id==null || id==ReferenceArmour || option.Id!=id || option.Slot!=Slot) return;
            var item=target.Items.Create(id,1);
            var members=GradeTargets(id).Where(i=>Record(i,Slot)==id && CanEquip(i,item)).ToArray();
            if(members.Length==0){Feedback="Cannot change this item";return;}
            var changed=members.Where(i=>QueuedFor(i)?.Quality!=option.Quality).ToArray();
            if(changed.Length>0)
            {
                SaveUndo();
                Revision++;
                foreach(int i in changed)
                {
                    var key=(Id(i),Slot);
                    if(option.Quality==null && Current(i)?.Record==id) pending.Remove(key);
                    else pending[key]=new Swap(Id(i),target.Items,new Pack(id,item.Name,Slot,Quality:option.Quality));
                }
            }
            CloseGrades();
            Feedback="";
        }
    }
}


