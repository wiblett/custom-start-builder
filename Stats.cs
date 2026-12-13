// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using Meitou.Data.Ui;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Data.Gameplay.Bodies;
using Stat=Meitou.Data.Gameplay.Bodies.StatsEnumerated;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    sealed record StatChange(CharacterId Member,Stat Skill,int Value);

    static class NativeStats
    {
        public static readonly Pack[] Rows=Read().ToArray();
        static IEnumerable<Pack> Read()
        {
            var type=AccessTools.TypeByName("Meitou.Game.Ui.StatsWindow");
            var panels=(Stat[][])AccessTools.Field(type,"StatPanels").GetValue(null);
            var headings=((int,string)[][])AccessTools.Field(type,"StatHeadings").GetValue(null);
            var label=AccessTools.Method(type,"StatLabelEnglish").CreateDelegate<Func<Stat,string>>();
            var seen=new HashSet<Stat>();
            for(int i=0;i<panels.Length;i++)
            {
                string section="Attributes";
                for(int j=0;j<panels[i].Length;j++)
                {
                    foreach(var (index,title) in headings[i]) if(index==j) section=title;
                    var skill=panels[i][j];
                    var key=StatsInfo.StorageOf(skill);
                    if(seen.Add(key)) yield return new Pack(key.ToString(),label(skill),"stats",Group:section);
                }
            }
        }
    }

    sealed partial class Picker
    {
        public bool StatsTab,EditedOnly;
        public bool Single=>StatsTab || Supplies;
        readonly Dictionary<(CharacterId id,Stat skill),string> drafts=new();
        public string StatProblem {get;private set;}
        public int EditedCount=>drafts.Count(e=>e.Key.id==focusId && Valid(e.Value));
        public string Draft(Stat s)=>drafts.GetValueOrDefault((focusId,s),"");
        public string BaseValue(Stat s)=>world.Characters.Cold(focusId.Slot).Stats.Stored(s).ToString("G",CultureInfo.InvariantCulture);
        public static bool Valid(string input)=>int.TryParse(input,NumberStyles.None,CultureInfo.InvariantCulture,out int n) && n<=100;
        public readonly List<Meitou.Data.Ui.UiControl> Inputs=new();
        public bool InputPressed;
        public readonly List<(string title,Pack[] cells)> Grid=new();
        public int RowTotal=>StatsTab?Grid.Count:Options.Length;
        public void LayoutStats(int columns)
        {
            Grid.Clear();
            foreach(var section in Options.GroupBy(row=>row.Group))
            {
                Grid.Add((section.Key,null));
                foreach(var cells in section.Chunk(columns)) Grid.Add((null,cells));
            }
        }
        public readonly Dictionary<Stat,UiRect> Bars=new();
        public (CharacterId member,Stat skill,UiRect bar)? Sliding;
        public void Slide(float x)
        {
            if(Sliding is not {} drag || !StatsTab || drag.member!=focusId) return;
            float value=Math.Clamp((x-drag.bar.X-8)/(drag.bar.Width-16),0,1);
            var field=Field(drag.skill);
            var level=Math.Round(value*100).ToString(CultureInfo.InvariantCulture);
            Fields.SetText("editor",field,level);
            ChangeStat(field,level,true);
        }
        public float SliderPosition(Stat s)
        {
            var value=Draft(s);
            float level=Valid(value)?int.Parse(value,CultureInfo.InvariantCulture):world.Characters.Cold(focusId.Slot).Stats.Stored(s);
            return Math.Clamp(level/100f,0,1);
        }
        public string Field(Stat s)=>"StatValue_"+Focused+"_"+s;
        public void StatRows()
        {
            Options=NativeStats.Rows.Where(row=>
                (!EditedOnly || Draft(Enum.Parse<Stat>(row.Id))!="") &&
                (row.Group+" "+row.Label).Contains(Query,StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        public void FilterStats(){ EditedOnly=!EditedOnly; Refresh(); }
        public void ChangeStat(string field,string input,bool intentional=false)
        {
            if(!StatsTab) return;
            var row=NativeStats.Rows.FirstOrDefault(r=>field=="StatValue_"+Focused+"_"+r.Id);
            if(row==null) return;
            var key=(focusId,Enum.Parse<Stat>(row.Id));
            // MyGUI republishes unchanged text on SelectAll and caret movement.
            // Typing or dragging the same number (including zero) is still an edit.
            if(!intentional && !drafts.ContainsKey(key) && input==BaseValue(key.Item2)) return;
            if(string.IsNullOrEmpty(input)) drafts.Remove(key);
            else drafts[key]=input;
            StatProblem=null;
            foreach(var (pair,value) in drafts)
                if(!Valid(value))
                {
                    var title=NativeStats.Rows.First(r=>r.Id==pair.skill.ToString()).Label;
                    StatProblem=$"#{Array.IndexOf(target.Members,pair.id)+1} {title} has an invalid value. Edit or Reset.";
                    break;
                }
            if(EditedOnly && string.IsNullOrEmpty(input) && !EditingStat) StatRows();
        }
        StatChange[] Changes()=>drafts.Select(e=>new StatChange(e.Key.id,e.Key.skill,
            int.Parse(e.Value,CultureInfo.InvariantCulture))).ToArray();
    }
}


