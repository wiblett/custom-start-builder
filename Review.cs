// SPDX-License-Identifier: GPL-3.0-or-later
using Stat=Meitou.Data.Gameplay.Bodies.StatsEnumerated;
using Meitou.Game.Host.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Editing;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    const string StartButton = "CustomStartBuilder.StartGame";
    sealed record Review(object Panel, object Session, World World, string[] Names, Picker Gear)
    {
        internal readonly StageLook Stage=new();
        internal readonly Face[] Faces=new Face[FaceSlots];
        internal System.Collections.IDictionary Shown;
    }
    static Review waiting;
    static object finishing;

    static object EditorSession(object panel) =>
        AccessTools.Field(panel.GetType(),"Editor").GetValue(panel);

    static bool Active()
    {
        if (waiting == null) return false;
        if (ReferenceEquals(waiting.Session,EditorSession(waiting.Panel)) &&
            ReferenceEquals(waiting.World,CurrentWorld())) return true;
        waiting = null;
        return false;
    }

    // Keep the native editor modal alive. Its pause, scene cover and the
    // ResumeAfterCreation guard stay in force until the user releases it.
    static bool BeforeConfirm(object __instance, bool __0)
    {
        if (ReferenceEquals(finishing,__instance)) return true;
        if (player == null || !worlds.Any()) return true;
        var world = CurrentWorld();
        if (!worlds.TryGetValue(world,out var target)) return true;
        var session = EditorSession(__instance);
        if (session == null) return true;
        T Read<T>(string key) => (T)AccessTools.Property(session.GetType(),key).GetValue(session);
        if (Read<EditKind>("Kind") != EditKind.Creation) return true;
        if (Active()) return false;

        // Preserve the game's Yes/Cancel prompt for unvisited characters.
        var roster = Read<IReadOnlyList<CharacterId>>("Characters");
        if (!__0 && Read<HashSet<CharacterId>>("Shown").Count < roster.Count) return true;

        var drafts = Read<Dictionary<CharacterId,CharacterDraft>>("Drafts");
        var names = target.Members.Select(id => drafts.TryGetValue(id,out var draft)
            ? draft.Name : world.Characters.NameOf(id)).ToArray();
        waiting = new Review(__instance,session,world,names,new Picker(world,target,drafts));
        waiting.Gear.Focus(0);
        RefreshStage();
        return false;
    }

    static MyGuiScreenHost Fields=>(MyGuiScreenHost)AccessTools.Field(player.GetType(),"FaithfulScreens").GetValue(player);
    static UiControl SearchBox;
    static bool Searching=>Fields.Focus is var f && f?.Item1=="editor" && f?.Item2=="BuilderSearch";
    static bool EditingStat=>Fields.Focus is {} f && f.Item1=="editor" && f.Item2.StartsWith("StatValue_");
    // Keep the native text buffer and the displayed draft synchronized before
    // ArrangeKeyboard compares the newly drawn caption with its active buffer.
    static void SyncStat(bool typed=false)
    {
        if(!EditingStat) return;
        var field=Fields.Focus.Value.Item2;
        string value=Fields.GetText("editor",field);
        waiting.Gear.ChangeStat(field,value,typed);
    }
    static void FinishStat()
    {
        if(!EditingStat) return;
        SyncStat();
        Fields.Blur();
        if(waiting.Gear.EditedOnly) waiting.Gear.StatRows();
    }
    static void FocusInput(UiControl input)
    {
        if(Fields.Focus?.Item2==input.Name) return;
        FinishStat();
        Fields.SetText("editor",input.Name,input.Caption);
        Fields.FocusDecoratedEdit("editor",ScreenControl(input,waiting.Gear.Scale));
        if(input!=SearchBox && input.Caption.Length>0) Fields.EditKey(UiEditKey.SelectAll,false);
    }
    static bool StatText(object __instance,char __0)
    {
        if(__instance!=player || !Active() || !EditingStat) return true;
        if(!char.IsControl(__0))
        {
            bool inserted=Fields.TextInput(__0);
            SyncStat(inserted);
        }
        return false;
    }
    static bool SearchKey(object __instance,Key __0,bool __1,bool __2,ref bool __result)
    {
        if(__instance!=player || !Active()) return true;
        var p=waiting.Gear;
        if(p.PickingGrade)
        {
            if(__0==Key.Escape) p.CloseGrades();
            else if(__0==Key.Down || __0==Key.Up) p.ScrollGrades(__0==Key.Down?1:-1);
            __result=true;
            return false;
        }
        if(__0==Key.Tab && p.StatsTab && p.Inputs.Count>0)
        {
            int current=p.Inputs.FindIndex(c=>c.Name==Fields.Focus?.Item2);
            int next=current<0?(__2?p.Inputs.Count-1:0):(current+(__2?-1:1)+p.Inputs.Count)%p.Inputs.Count;
            FocusInput(p.Inputs[next]);
        }
        else if(EditingStat)
        {
            if(__0==Key.Enter || __0==Key.Escape) FinishStat();
            else
            {
                AccessTools.Method(player.GetType(),"EditFocusKey").Invoke(player,new object[]{__0,__1,__2});
                SyncStat();
            }
        }
        else if(__0==Key.Tab && SearchBox!=null)
        {
            if(Searching || EditingStat) Fields.Blur();
            else Fields.FocusDecoratedEdit("editor",ScreenControl(SearchBox,p.Scale));
        }
        else if(!Searching && !EditingStat) return true;
        else if(__0==Key.Escape) Fields.Blur();
        else AccessTools.Method(player.GetType(),"EditFocusKey").Invoke(player,new object[]{__0,__1,__2});
        __result=true;
        return false;
    }

    static bool ReviewEscape(object __instance, ref bool __result)
    {
        if (__instance != player || !Active()) return true;
        waiting.Gear.CloseGrades();
        FinishStat();
        if(Searching) Fields.Blur();
        __result = true;
        return false;
    }

    static bool ReviewAction(object __instance, MyGuiEvent __0)
    {
        if(Active() && waiting.Panel==__instance && waiting.Gear.PickingGrade &&
            !__0.Widget.StartsWith("Grade_") && __0.Widget!="Quality")
        {
            // Dismissal is consumed even if the UI dispatches an underlying control.
            waiting.Gear.CloseGrades();
            return false;
        }
        if (__0.Widget != StartButton)
        {
            if (!Active() || waiting.Panel != __instance) return true;
            var picker=waiting.Gear;
            int previous=picker.Focused,version=picker.Revision;
            string key=__0.Widget;
            if(EditingStat && !key.StartsWith("StatValue_") && key!="BuilderSearch") FinishStat();
            if(key=="EditedOnly") picker.FilterStats();
            else if(key.StartsWith("StatValue_") && __0.Action=="text")
            {
                picker.ChangeStat(key,__0.Text);

            }
            else if(key.StartsWith("Reset_StatValue_"))
            {
                var field=key.Substring(6);
                Fields.SetText("editor",field,"");
                picker.ChangeStat(field,"");
            }
            else if(key.StartsWith("FaceHit") && int.TryParse(key.Substring(7),out int who)) picker.Focus(who);
            else if(key.StartsWith("IconHit") && int.TryParse(key.Substring(7),out int which)) picker.Choose(which,waiting.Names);
            else if(key.StartsWith("Slot_"))
            {
                picker.Open(key.Substring(5).Replace("_sub","").Replace("_equipped","").Replace("_icon",""));
                var host=(MyGuiScreenHost)AccessTools.Field(player.GetType(),"FaithfulScreens").GetValue(player);
                if(Searching) host.Blur();
                host.SetText("editor","BuilderSearch","");
            }
            else if(key.StartsWith("SupplyGroup_"))
            {
                if(Searching || EditingStat) Fields.Blur();
                Fields.SetText("editor","BuilderSearch","");
                picker.Category(key.Substring(12));
            }
            else if(key.StartsWith("Plus_") && int.TryParse(key.Substring(5),out int add)) picker.Adjust(add,1);
            else if(key.StartsWith("Minus_") && int.TryParse(key.Substring(6),out int sub)) picker.Adjust(sub,-1);
            else if(key=="Quality"){ if(Searching) Fields.Blur(); picker.ToggleGrades(); }
            else if(key=="Grade_Up") picker.ScrollGrades(-1);
            else if(key=="Grade_Down") picker.ScrollGrades(1);
            else if(key.StartsWith("Grade_") && int.TryParse(key.Substring(6),out int grade)) picker.SelectGrade(grade);
            else if(key=="BuilderFilter") picker.Cycle();
            else if(key=="BuilderSearch" && __0.Action=="text") picker.Search(__0.Text);
            else if (key.StartsWith("BuilderName") && int.TryParse(key.Substring(11),out int member))
                picker.Focus(member);
            else if (key.StartsWith("BuilderBag") && int.TryParse(key.Substring(10),out int bag))
                picker.Choose(bag,waiting.Names);
            else if (key.StartsWith("BuilderTick") && int.TryParse(key.Substring(11),out int tick))
                picker.Toggle(tick);
            else if (key=="BuilderAll" || key=="BuilderAllTick") picker.ToggleAll();
            else if(key=="BuilderNone") picker.Choose(-1,waiting.Names);
            else if(key=="BuilderUndo") picker.Undo();
            if(version!=picker.Revision) picker.ValidateSupplies();
            if(previous!=picker.Focused || version!=picker.Revision) RefreshStage();

            return false;
        }
        if (!Active() || waiting.Panel != __instance || finishing != null) return false;
        var review=waiting;
        FinishStat();
        if(review.Gear.StatProblem!=null || !review.Gear.ValidateSupplies()) return false;
        if(Searching || EditingStat) Fields.Blur();
        committed.Add(review.World,review.Gear.Batch());
        // Consume the click before re-entering the native method. Only it
        // queues the edits and FinishCreation, closes the editor and sets speed.
        waiting = null;
        finishing = __instance;
        try { AccessTools.Method(__instance.GetType(),"ConfirmEditor").Invoke(__instance,new object[]{true}); }
        catch
        {
            committed.Remove(review.World);
            throw;
        }
        finally { finishing = null; }
        return false;
    }

    // A ready EditorBar clears StageRequest in 0.27.0. Preserve the single
    // rotatable stage and load a static background from the game's own UI.
    sealed partial class Picker
    {
        public float Scale=1;
        public string Scenery;
    }

    static void StageOnly(ref bool __result)
    {
        if(waiting!=null && Active()) __result=false;
    }
    static void StageSize(ref (int,int)? __result)
    {
        if(waiting==null || !Active()) return;
        var box=waiting.Gear.Stage;
        float scale=waiting.Gear.Scale;
        if(box.Width>0) __result=((int)MathF.Round(box.Width*scale),(int)MathF.Round(box.Height*scale));
    }
    static void RefreshStage()
    {
        var session=waiting.Session;
        var panel=waiting.Panel;
        var t=session.GetType();
        var g=waiting.Gear;
        var id=g.Id(g.Focused);
        var members=(IReadOnlyList<CharacterId>)AccessTools.Property(t,"Characters").GetValue(session);
        AccessTools.Field(t,"Index").SetValue(session,members.ToList().IndexOf(id));
        AccessTools.Field(t,"Clothes").SetValue(session,true);
        AccessTools.Field(t,"Tab").SetValue(session,EditorTab.Body);
        AccessTools.Method(panel.GetType(),"Draft").Invoke(panel,new object[]{id});
        var stage=waiting.Stage;
        if(stage.Owner!=id)
        {
            // The stage texture is shared. Never publish it for a different member.
            stage.Owner=id;
            stage.Shown=null;
            stage.Visible=false;
            var previews=AccessTools.Property(panel.GetType(),"Previews").GetValue(panel);
            AccessTools.Method(previews.GetType(),"Clear").Invoke(previews,null);
        }
        stage.Pending=null;
        stage.Revision=-1;
    }

    sealed class StageLook
    {
        public CharacterId? Owner;
        public int Revision=-1;
        public CharacterAppearance Shown,Pending;
        public bool Visible;
    }

    // The editor feed coalesces a null EditorPreview to the pre-creation world
    // appearance. Own this one entry during review, including its pending look.
    static bool PreviewOutfit(object __instance,CharacterId __0,CharacterAppearance __1,ref CharacterAppearance __result)
    {
        var stage=waiting?.Stage;
        if(stage?.Owner!=__0 || !Active()) return true;
        var g=waiting.Gear;
        T Callback<T>(string name)=>(T)AccessTools.Property(__instance.GetType(),name).GetValue(__instance);
        if(stage.Revision!=g.Revision && __1?.Loadout!=null && CurrentDrafts().TryGetValue(__0,out var draft))
        {
            var source=Callback<Func<string,Loadout,bool,CharacterAppearance>>("PreviewSource");
            if(source!=null)
            {
                var kit=QueuedOutfit(g,__0,__1.Loadout);
                var worn=Meitou.Simulation.Saving.SavedKit.Wear(kit,draft.Record,g.Database);
                var look=source(__1.Character?.StringId,worn,__1.Shaved);
                if(look!=null && look.Race==draft.Race)
                {
                    stage.Pending=look;
                    stage.Revision=g.Revision;
                    Callback<Action<CharacterAppearance>>("PreviewFetch")?.Invoke(look);
                    Callback<Action<CharacterAppearance,bool>>("PreviewWarm")?.Invoke(look,true);
                }
            }
        }
        // Poll only the current request. A retired fetch can finish warming
        // assets, but cannot publish its result or start an editor crossfade.
        if(stage.Pending is {} next && stage.Revision==g.Revision &&
            Callback<Func<CharacterAppearance,bool>>("PreviewReady")?.Invoke(next)==true)
        {
            stage.Shown=next;
            stage.Pending=null;
        }
        __result=stage.Shown??stage.Pending;
        return false;
    }

    static bool StagePending(CharacterId __0,ref CharacterAppearance __result)
    {
        if(waiting?.Stage.Owner!=__0) return true;
        __result=waiting.Stage.Pending;
        return false;
    }

    static void StageDrawn(object __instance)
    {
        if(waiting?.Stage is not {Visible:false,Shown:{} shown} stage) return;
        var renderer=__instance.GetType();
        var request=AccessTools.Property(renderer,"StageRequest").GetValue(__instance);
        if(request==null) return;
        var key=(long)AccessTools.Property(request.GetType(),"Key").GetValue(request);
        var draws=(Meitou.Game.Rendering.Frame.CharacterDrawList)AccessTools.Property(renderer,"Draws").GetValue(__instance);
        stage.Visible=draws.Items.Any(item=>item.Key==key && ReferenceEquals(item.Appearance,shown));
    }

    static Loadout QueuedOutfit(Picker g,CharacterId member,Loadout src)
    {
        var kit=new Loadout {Seed=src.Seed,Character=src.Character,Faction=src.Faction,Race=src.Race,
            Female=src.Female,Appearance=src.Appearance,Generated=src.Generated,MorphIndex=src.MorphIndex,
            Backpack=src.Backpack,Crossbow=src.Crossbow,Decapitated=src.Decapitated};
        kit.Clothing.AddRange(src.Clothing);
        kit.Carried.AddRange(src.Carried);
        kit.Weapons.AddRange(src.Weapons);
        src.Limbs.CopyTo(kit.Limbs,0);
        foreach(var change in g.Outfit(member))
        {
            var slot=change.Choice.Slot;
            var record=change.Choice.Id==null?null:g.Database.Find(change.Choice.Id);
            if(slot==BagSlot) kit.Backpack=record==null?null:new LoadoutItem(record){Section=slot};
            else if(slot=="back" || slot=="hip")
            {
                kit.Weapons.RemoveAll(w=>w.Section==slot);
                if(kit.Crossbow?.Section==slot) kit.Crossbow=null;
                if(record==null) continue;
                var weapon=new LoadoutWeapon(record){Section=slot};
                if(change.Choice.Quality is {} grade)
                    weapon=weapon with { Level=grade.Level,Manufacturer=grade.Maker==null?null:g.Database.Find(grade.Maker),
                        Model=grade.Model==null?null:g.Database.Find(grade.Model) };
                if(record.Type==Meitou.Data.Fcs.FcsRecordType.Crossbow) kit.Crossbow=weapon;
                else kit.Weapons.Add(weapon);
            }
            else
            {
                kit.Clothing.RemoveAll(i=>i.Record.Type==Meitou.Data.Fcs.FcsRecordType.Armour &&
                    !HairPart(g.Database,i.Record.StringId) &&
                    (i.Section==slot || i.Record.GetInt("slot")==Meitou.Simulation.Items.InventoryCommands.SectionSlot(slot)));
                if(record!=null)
                {
                    var piece=new LoadoutItem(record){Section=slot};
                    kit.Clothing.Add(change.Choice.Quality is {} grade?piece with {Quality=grade.Level}:piece);
                }
            }
        }
        return kit;
    }



    static bool GearMouseDown(object __instance,MouseButton __0,Vector2 __1,ref bool __result)
    {
        if(__0!=MouseButton.Left || player!=__instance || !Active()) return true;
        var p=waiting.Gear;
        __1/=p.Scale;
        p.Dragging=false;
        p.DragRoster=false;
        p.RotationX=null;
        p.InputPressed=false;
        if(p.PickingGrade)
        {
            var menu=p.GradeMenu;
            if(__1.X>=menu.X && __1.X<menu.X+menu.Width && __1.Y>=menu.Y && __1.Y<menu.Y+menu.Height) return true;
            p.CloseGrades();
            p.InputPressed=true;
            __result=true;
            return false;
        }
        p.Sliding=null;
        if(p.StatsTab)
        {
            foreach(var input in p.Inputs)
            {
                var rect=input.Bounds;
                if(__1.X<rect.X || __1.X>=rect.X+rect.Width || __1.Y<rect.Y || __1.Y>=rect.Y+rect.Height) continue;
                FocusInput(input);
                p.InputPressed=true;
                __result=true;
                return false;
            }
            FinishStat();
            foreach(var (skill,bar) in p.Bars)
            {
                if(__1.X<bar.X || __1.X>=bar.X+bar.Width || __1.Y<bar.Y || __1.Y>=bar.Y+bar.Height) continue;
                if(Searching) Fields.Blur();
                p.Sliding=(p.Id(p.Focused),skill,bar);
                p.Slide(__1.X);
                __result=true;
                return false;
            }
        }
        var box=p.Stage;
        if(!p.StatsTab && __1.X>=box.X && __1.X<box.X+box.Width && __1.Y>=box.Y && __1.Y<box.Y+box.Height)
        {
            p.RotationX=__1.X;
            __result=true;
            return false;
        }

        var track=p.RosterTrack;
        if(p.RosterLimit>0 && __1.X>=track.X && __1.X<track.X+track.Width &&
            __1.Y>=track.Y && __1.Y<track.Y+track.Height)
        {
            float grab=__1.Y-p.RosterThumb.Y;
            p.RosterGrab=grab>=0 && grab<p.RosterThumb.Height?grab:p.RosterThumb.Height/2;
            p.DragRoster=true;
            p.MoveRoster(__1.Y);
            __result=true;
            return false;
        }
        var t=p.Track;
        if(p.Limit==0 || __1.X<t.X || __1.X>=t.X+t.Width || __1.Y<t.Y || __1.Y>=t.Y+t.Height) return true;
        float delta=__1.Y-p.Thumb.Y;
        FinishStat();
        p.Grab=delta>=0 && delta<p.Thumb.Height?delta:p.Thumb.Height/2;
        p.Dragging=true;
        p.Drag(__1.Y);
        __result=true;
        return false;
    }
    static bool GearMouseMove(object __instance,Vector2 __0)
    {
        if(player!=__instance || !Active()) return true;
        var p=waiting.Gear;
        var screenPoint=__0;
        __0/=p.Scale;
        if(p.Sliding.HasValue) p.Slide(__0.X);
        else if(p.RotationX is float last)
        {
            var orbit=AccessTools.Property(waiting.Session.GetType(),"Orbit").GetValue(waiting.Session);
            AccessTools.Method(orbit.GetType(),"Drag").Invoke(orbit,new object[]{__0.X-last,0f});
            p.RotationX=__0.X;
        }
        else if(p.DragRoster) p.MoveRoster(__0.Y);
        else if(p.Dragging) p.Drag(__0.Y);
        else return true;
        AccessTools.Field(player.GetType(),"Mouse").SetValue(player,screenPoint);
        return false;
    }
    static bool GearMouseUp(object __instance,MouseButton __0,Vector2 __1)
    {
        if(__0!=MouseButton.Left || player!=__instance || !Active()) return true;
        var p=waiting.Gear;
        if(p.Sliding.HasValue){ p.Slide(__1.X/p.Scale); p.Sliding=null; return false; }
        if(p.InputPressed){ p.InputPressed=false; return false; }
        if(!p.DragRoster && !p.Dragging && !p.RotationX.HasValue) return true;
        GearMouseMove(__instance,__1);
        p.Dragging=false;
        p.DragRoster=false;
        p.RotationX=null;
        return false;
    }

    static bool GearScroll(object __instance,Vector2 __0,float __1,ref bool __result)
    {
        if(player!=__instance || !Active() || __1==0) return true;

        if(waiting.Gear.PickingGrade)
        {
            waiting.Gear.ScrollGrades(-Math.Sign(__1)*3);
            __result=true;
            return false;
        }
        __0/=waiting.Gear.Scale;
        var roster=waiting.Gear.RosterBounds;
        if(__0.X>=roster.X && __0.X<roster.X+roster.Width && __0.Y>=roster.Y && __0.Y<roster.Y+roster.Height)
        {
            waiting.Gear.ScrollRows(-Math.Sign(__1)*3);
            __result=true;
            return false;
        }
        var b=waiting.Gear.ListBounds;
        if(__0.X>=b.X && __0.X<b.X+b.Width && __0.Y>=b.Y && __0.Y<b.Y+b.Height)
            { FinishStat(); waiting.Gear.Dragging=false; waiting.Gear.Scroll(-Math.Sign(__1)*3); }
        __result=true;
        return false;
    }

    // One prototype texture per painter, independent of the scrolling icon queue.
    const string PolearmImage="CustomStartBuilder.InspectPolearm";
    static bool PolearmReady(object painter,string path)
    {
        if(painter==null || string.IsNullOrEmpty(path)) return false;
        if((bool)AccessTools.Method(Painter,"HasTexture").Invoke(painter,new object[]{PolearmImage})) return true;
        if(!System.IO.File.Exists(path)) return false;
        var image=Meitou.Data.Textures.TextureLoader.LoadImage(System.IO.File.ReadAllBytes(path));
        if(image==null) return false;
        AccessTools.Method(Painter,"SetImage").Invoke(painter,new object[]{PolearmImage,image,false});
        return true;
    }
    static readonly Type Painter=typeof(UiHost).Assembly.GetType("Meitou.Game.Rendering.Ui.UiPainter");
    static readonly System.Reflection.MethodInfo RenderIcon=AccessTools.Method(Painter,"RenderedIconTexture"),
        FileIcon=AccessTools.Method(Painter,"IconTexture");
    static object Part(string prop)=>AccessTools.Property(player.GetType(),prop).GetValue(player);

    // Supply art is normally a static PNG. Read its header only once per
    // review. Rendered icons use the logical source region, not the padded
    // power-of-two texture allocated by the renderer.
    static float SourceAspect(string path,float fallback)
    {
        if(string.IsNullOrEmpty(path)) return fallback;
        try
        {
            using var stream=System.IO.File.OpenRead(path);
            Span<byte> header=stackalloc byte[24];
            stream.ReadExactly(header);
            int Big(int offset,ReadOnlySpan<byte> bytes) =>
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(offset,4));
            if(Big(0,header)==unchecked((int)0x89504E47) && Big(12,header)==0x49484452)
            {
                int w=Big(16,header),h=Big(20,header);
                if(w>0 && h>0) return (float)w/h;
            }
        }
        catch(System.IO.IOException) {}
        catch(UnauthorizedAccessException) {}
        return fallback;
    }

    // The review has its own fixed-size layout. Transform its final rectangles
    // and native controls together; custom pointer handlers use the inverse.
    static UiControl ScreenControl(UiControl c,float scale)
    {
        if(scale==1) return c;
        var b=c.Bounds;
        var bounds=new UiRect(b.X*scale,b.Y*scale,b.Width*scale,b.Height*scale);
        if(c.Type is not ("TextBox" or "EditBox" or "Button") || (c.Caption=="" && c.Type!="EditBox"))
            return c with { Bounds=bounds };
        var props=new Dictionary<string,string>(c.Properties);
        if(!int.TryParse(props.GetValueOrDefault("FontPixels"),out int pixels))
            pixels=props.GetValueOrDefault("FontName")=="Kenshi_StandardFont_MediumSmall"?16:18;
        props["FontPixels"]=MathF.Round(pixels*scale).ToString();
        props["MinimumTextPixels"]=props["FontPixels"];
        if(props.TryGetValue("TextPadding",out var padding))
            props["TextPadding"]=string.Join(" ",padding.Split(' ').Select(p=>MathF.Round(int.Parse(p)*scale)));
        return c with {Bounds=bounds,Properties=props};
    }

    static string BackgroundFile(object panel)
    {
        var resolve=(Func<string,string>)AccessTools.Field(panel.GetType(),"FindAsset").GetValue(panel);
        const string name="loading_screen9.dds";
        var path=resolve?.Invoke(name);
        if(!System.IO.File.Exists(path) &&
           AccessTools.Property(panel.GetType(),"EditorData").GetValue(panel) is ValueTuple<Meitou.Data.GameDatabase,string> data)
            path=System.IO.Path.Combine(data.Item2,"data","gui","gfx",name);
        return System.IO.File.Exists(path)?path:"";
    }

    static void ReviewControls(object __instance,string __0,List<UiControl> __1)
    {
        if (__0!="editor" || player!=__instance || !Active()) return;
        int screenWidth=(int)AccessTools.Field(__instance.GetType(),"Width").GetValue(__instance);
        int screenHeight=(int)AccessTools.Field(__instance.GetType(),"Height").GetValue(__instance);
        float scale=screenWidth>=3840 && screenHeight>=2160?1.25f:1;
        float width=screenWidth/scale,height=screenHeight/scale;
        var names=waiting.Names;
        var picker=waiting.Gear;

        picker.Scale=scale;
        float w=Math.Min(width-48,1840),left=(width-w)/2;
        // Keep the roster width stable across tabs so the stats grid retains its breakpoint.
        float roster=Math.Max(198,w*.176f),stageX=left+roster+22;
        float stageW=MathF.Round((int)(w*.16f)*scale)/scale,mid=stageX+stageW+8;
        float center=Math.Max(202,w*.18f),right=mid+center+22,pane=left+w-right;
        float h=Math.Min(1040,height-48),top=(height-h)/2;
        var text=new Dictionary<string,string>{{"FontName","Kenshi_StandardFont_Medium"},{"TextAlign","Center"},{"WordWrap","true"}};

        var small=new Dictionary<string,string>(text){["FontName"]="Kenshi_StandardFont_MediumSmall",["TextPadding"]="4 0 4 0"};
        var itemText=new Dictionary<string,string>(small){["TextAlign"]="Left VCenter",["TextPadding"]="8 0 4 0"};
        __1.Clear();
        __1.Add(new UiControl("BuilderCover","Widget",new(0,0,width,height),"","","",true,
            new Dictionary<string,string>(),new Vector4(0,0,0,1),Pickable:true));
        picker.Scenery??=BackgroundFile(waiting.Panel);
        if(picker.Scenery.Length>0)
        {
            float u=Math.Min(1,width/height*9/16),v=Math.Min(1,height/width*16/9);
            Art("BuilderScenery","",new(0,0,width,height),new(){
                {"ImageTexture",(string)FileIcon.Invoke(null,new object[]{picker.Scenery})},
                {"ImageUv",FormattableString.Invariant($"{(1-u)/2} {(1-v)/2} {u} {v}")}});
            __1.Add(new UiControl("BuilderShade","Widget",new(0,0,width,height),"","","",true,
                new Dictionary<string,string>(),new Vector4(.018f,.016f,.014f,.62f),Pickable:false));
        }
        void Label(string id,string caption,float x,float y,float span) =>
            __1.Add(new UiControl(id,"TextBox",new(x,y,span,28),caption,"","",true,text,
                Vector4.Zero,Vector4.One,Pickable:false));
        void Button(string id,string caption,float x,float y,float span,float size=36,bool enabled=true,string skin="Kenshi_Button1Skin") =>
            __1.Add(new UiControl(id,"Button",new(x,y,span,size),caption,id,skin,enabled,
                span<165 || id.StartsWith("BuilderName") ? small : text,Vector4.Zero,Pickable:true));
        void Tick(string id,bool on,float y,float size)
        {
            string state=on?"true":"false";
            var props=new Dictionary<string,string>{{"Checked",state},{"StateSelected",state}};
            __1.Add(new UiControl(id,"Button",new(left,y,size,size),"",id,"Kenshi_TickBoxSkin",true,
                props,Vector4.Zero,Pickable:true));
        }

        void Art(string id,string skin,UiRect area,Dictionary<string,string> props=null)=>
            __1.Add(new UiControl(id,props==null?"Widget":"ImageBox",area,"","",skin,true,
                props??new(),Vector4.Zero,Pickable:false));
        void Backdrop(string id,UiRect area) =>
            __1.Add(new UiControl(id,"Widget",area,"","","",true,new Dictionary<string,string>(),
                new Vector4(.17f,.165f,.15f,1),Pickable:false));

        (UiRect track,UiRect thumb) Scrollbar(string prefix,float x,float y,float length,float visible,float ratio)
        {
            float size=Math.Min(length,Math.Max(28,length*visible));
            var track=new UiRect(x+4,y,16,length);
            var thumb=new UiRect(track.X+2,y+(length-size)*Math.Clamp(ratio,0,1),track.Width-4,size);
            __1.Add(new UiControl(prefix+"Track","Widget",track,"","","",true,
                new Dictionary<string,string>(),new Vector4(.075f,.067f,.055f,1),Pickable:false));
            // Nine-slice panel borders can exceed the requested width. Paint exact logical bounds.
            __1.Add(new UiControl(prefix+"Thumb","Widget",thumb,"","","",true,
                new Dictionary<string,string>(),new Vector4(.56f,.48f,.37f,1),Pickable:false));
            return (track,thumb);
        }
        Art("RosterPanel","Kenshi_GenericWindowSkin",new(left-14,top-14,roster+24,h+28));
        float stageH=MathF.Round((int)Math.Min(h-90,stageW*2.15f)*scale)/scale;
        picker.Stage=new(stageX,top+(h-stageH)/2,stageW,stageH);
        bool wideStats=picker.StatsTab;
        if(wideStats){ right=stageX; pane=left+w-right; }
        else
        {

            float combined=mid+center-stageX;
            Art("PreviewPanel","Kenshi_GenericWindowSkin",new(stageX-9,top-14,combined+18,h+28));
            bool group=!picker.Single && picker.Checks>0;
            string name=names[picker.Focused];
            Label(group?"PreviewName":"Target",group?name:"Editing "+name,stageX,top,combined);
            if(waiting.Stage.Visible) Art("GearStage","",picker.Stage,new(){{"ImageTexture","meitou:stage"},{"ImageFlipV","true"}});
            Label("RotateHint","Drag to rotate",picker.Stage.X,picker.Stage.Y+picker.Stage.Height+6,picker.Stage.Width);
        }
        Art("GearPanel","Kenshi_InventoryWindowSkin",new(right-8,top-14,pane+22,h+28));
        string slot=picker.Slot;
        Label("RosterTitle","Squad Gear",left,top,roster);
        if(!picker.Single)
        {
            Tick("BuilderAllTick",picker.Checks==names.Length,top+43,24);
            Button("BuilderAll","Select All",left+32,top+36,roster-32);
        }
        else Label("SingleRecipient","Select a member",left,top+40,roster);
        var bar=Part("PortraitBar");

        var rect=AccessTools.Method(bar.GetType(),"PortraitRect");
        const float row=64;
        picker.RosterBounds=new(left-10,top,roster+18,h);
        picker.RowCount=Math.Clamp((int)((h-82)/row),1,FaceSlots);
        picker.FirstRow=Math.Clamp(picker.FirstRow,0,picker.RosterLimit);
        float usable=roster;
        if(picker.RosterLimit>0)
        {
            usable-=27;
            float ratio=picker.DragRoster?picker.RosterFraction:(float)picker.FirstRow/picker.RosterLimit;
            (picker.RosterTrack,picker.RosterThumb)=Scrollbar("Roster",left+roster-23,top+80,
                picker.RowCount*row-4,(float)picker.RowCount/names.Length,ratio);
        }
        for(int j=picker.FirstRow;j<Math.Min(names.Length,picker.FirstRow+picker.RowCount);j++)
        {
            float y=top+80+(j-picker.FirstRow)*row,face=Math.Min(54,usable*.245f);
            if(picker.Focused==j)
            {
                Art("FocusedMember","Kenshi_FloatingPanelThinSkin",new(left-4,y,usable+6,row-2));
                __1.Add(new UiControl("FocusStripe","Widget",new(left-6,y+2,4,row-6),"","","",true,
                    text,new Vector4(1,.65f,.17f,1),Pickable:false));
            }
            if(!picker.Single) Tick("BuilderTick"+j,picker.Checked(j),y+20,24);
            var box=new UiRect(left+(picker.Single?0:29),y+(row-face)/2,face,face);
            Backdrop("FaceBase"+j,box);
            int cell=j%FaceSlots;
            if(FaceReady(picker.Id(j),cell))
                Art("Portrait"+j,"",box,new(){{"ImageTexture","meitou:portraits"},{"ImageFlipV","true"},
                    {"ImageRect",(string)rect.Invoke(bar,new object[]{cell})}});

            Art("Frame"+j,"Kenshi_PortraitFrameSkin",box);
            Button("FaceHit"+j,"",box.X,box.Y,face,face,true,"");
            Button("BuilderName"+j,(j+1)+". "+names[j],box.X+face+4,y,left+usable-box.X-face-4,row-3,
                true,picker.Focused==j?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin");
        }
        float bottom=top+h;
        var cells=Part("ItemCells");
        var icons=(Meitou.Data.Gameplay.ItemIcons)AccessTools.Field(cells.GetType(),"ItemIcons").GetValue(cells);
        void Icon(string key,string record,UiRect area,Grade grade=null)
        {
            if(record==null) return;
            var rec=picker.Database.Find(record);
            string metal=rec?.Type==Meitou.Data.Fcs.FcsRecordType.Weapon?(grade?.Model??picker.IconMetal):"";
            var icon=icons?.Choose(record,metal,"");
            bool file=grade?.Model==null && icon?.Source.ToString()=="File";
            string texture=(string)(file?FileIcon.Invoke(null,new object[]{icon.Value.File}):
                RenderIcon.Invoke(null,new object[]{record,metal,icon?.Colour??""}));
            // Render targets are power-of-two textures. Use the inventory display
            // aspect, keeping the native projection and full UVs on both surfaces.
            if(rec!=null && ((picker.Supplies && key.StartsWith("GearIcon")) ||
                (rec.Type==Meitou.Data.Fcs.FcsRecordType.Armour &&
                 rec.GetInt("slot")==Meitou.Simulation.Items.InventoryCommands.SectionSlot("head"))))
            {
                if(!picker.IconRatios.TryGetValue(record,out float aspect))
                {
                    var style=Meitou.Data.Gameplay.ItemIconStyle.Of(rec,null);
                    aspect=SourceAspect(file?icon.Value.File:null,style.Aspect);
                    if(!float.IsFinite(aspect) || aspect<=0) aspect=1;
                    picker.IconRatios[record]=aspect;
                }
                float wFit=Math.Min(area.Width-6,(area.Height-6)*aspect),hFit=wFit/aspect;
                area=new(area.X+(area.Width-wFit)/2,area.Y+(area.Height-hFit)/2,wFit,hFit);
            }
            if(rec?.Type is Meitou.Data.Fcs.FcsRecordType.Weapon or Meitou.Data.Fcs.FcsRecordType.Crossbow)
            {
                var painter=AccessTools.Field(player.GetType(),"UiPainter").GetValue(player);
                bool Ready(string method,string value)=>painter!=null &&
                    (bool)AccessTools.Method(Painter,method).Invoke(painter,new object[]{value});
                bool ready=file && Ready("IconReady",icon.Value.File);
                if(!ready && file && key=="InspectionImage" && rec.Name=="Polearm" && !picker.InspectFailed)
                {
                    try
                    {
                        if(PolearmReady(painter,icon.Value.File)){texture=PolearmImage;ready=true;}
                    }
                    catch(Exception failure)
                    {
                        picker.InspectFailed=true;
                        log("Polearm inspection: "+failure.GetBaseException().Message);
                    }
                }
                // File decoding and inventory mesh rendering have independent caches.
                // Keep requesting the preferred file while using a ready render.
                if(!ready)
                {
                    file=false;
                    texture=(string)RenderIcon.Invoke(null,new object[]{record,metal,icon?.Colour??""});
                    ready=Ready("RenderedIconReady",texture);
                    if(!ready && metal.Length>0 && grade?.Model==null)
                    {
                        texture=(string)RenderIcon.Invoke(null,new object[]{record,"",""});
                        ready=Ready("RenderedIconReady",texture);
                    }
                }
                if(!ready)
                {
                    if(key=="InspectionImage")
                    {
                        Label("InspectionLoading","Preview unavailable",area.X,area.Y+(area.Height-28)/2,area.Width);
                        return;
                    }
                    float unit=Math.Min(area.Width/28,area.Height/12);
                    float x=area.X+area.Width/2-12*unit,y=area.Y+area.Height/2;
                    void Stroke(int n,float pos,float len,float thick)=>
                        __1.Add(new UiControl(key+"Fallback"+n,"Widget",
                            new(x+pos*unit,y-thick*unit/2,len*unit,thick*unit),"","","",true,
                            new Dictionary<string,string>(),new Vector4(.84f,.79f,.65f,1),Pickable:false));
                    Stroke(0,0,5,1.5f);
                    Stroke(1,4,1.5f,8);
                    Stroke(2,5,15,4);
                    Stroke(3,20,2,3);
                    Stroke(4,22,2,1.5f);
                    return;
                }
                var style=Meitou.Data.Gameplay.ItemIconStyle.Of(rec,metal==""?null:picker.Database.Find(metal));
                float ratio=style.Aspect;
                float iw=Math.Min(area.Width-4,(area.Height-4)*ratio),ih=iw/ratio;
                area=new(area.X+(area.Width-iw)/2,area.Y+(area.Height-ih)/2,iw,ih);
            }
            Art(key,"",area,new(){{"ImageTexture",texture},{"ImageFlipV",file?"false":"true"}});
        }
        int focus=picker.Focused;
        var selectedWeapon=picker.Weapons?picker.Equipped(focus,slot):null;
        Grade WeaponGrade(string record)=>selectedWeapon?.Id==record?selectedWeapon?.Quality:null;
        if(!wideStats)
        {
            float stride=Math.Min(76,(h-48)/Slots.Count);
            float first=top+40+(h-48-stride*Slots.Count)/2;
            int line=0;
            foreach(var pair in Slots)
            {
                float y=first+line++*stride,side=Math.Min(stride-8,center*.20f);
                var area=new UiRect(mid,y+(stride-side)/2,side,side);
                Backdrop("EquipBase"+pair.Key,area);
                var worn=picker.Equipped(focus,pair.Key);
                Icon("Worn"+pair.Key,worn.Id,area,worn.Quality);
                string title=pair.Key==BagSlot?"Backpack":pair.Value;
                var value=worn.Label;
                if(worn.Quality is {} grade)
                    title+=" / "+grade.Label.Split(" / ")[0];
                bool active=!picker.Single && pair.Key==slot;
                string id="Slot_"+pair.Key+"_equipped";
                float x=mid+side+4,span=center-side-4;
                Button(id,"",x,y+2,span,stride-5,true,active?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin");
                // Separate text from the button skin's caption insets. A long value
                // can use two lines without moving the slot title outside its row.
                void Detail(string suffix,string caption,float topY,float high,int pixels,Vector4 colour)
                {
                    var style=new Dictionary<string,string>(itemText) {
                        ["FontPixels"]=pixels.ToString(),["TextPadding"]="0 0 0 0"
                    };
                    __1.Add(new UiControl(id+suffix,"TextBox",new(x+8,topY,span-16,high),caption,"","",true,
                        style,Vector4.Zero,colour,Pickable:false));
                }
                Detail("Title",title,y+5,19,span<190 && title.Length>17?12:14,active?new Vector4(1,.79f,.4f,1):new Vector4(.88f,.81f,.68f,1));
                Detail("Value",value=="None"?"Empty":value,y+24,stride-31,
                    span<180 || value.Length>28?13:15,value=="None"?new Vector4(.68f,.66f,.6f,1):Vector4.One);
                Button("Slot_"+pair.Key+"_icon","",area.X,area.Y,side,side,true,"");
            }
        }

        // Reserve space for the longer captions including both skins' insets.
        // Keep the Stats tab clear of the native Feedback button at the top right.
        float tabTop=left<170 ? Math.Max(top,50) : top;
        bool stacked=pane<680;
        var amber=new Vector4(1,.81f,.46f,1);
        var muted=new Vector4(.77f,.73f,.64f,1);
        void TabButton(string key,string title,UiRect box,bool on,Dictionary<string,string> style)
        {
            __1.Add(new UiControl(key,"Button",box,title,key,
                on?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin",true,style,Vector4.Zero,
                on?amber:null,HoverColour:on?amber:null,ActiveColour:amber,Pickable:true));
            if(on) __1.Add(new UiControl("Active_"+key,"Widget",
                new(box.X+4,box.Y+box.Height,box.Width-8,3),"","","",true,text,amber,Pickable:false));
        }
        void Tab(string id,string title,int n,bool on)
        {
            (float start,float end,int row)=!stacked ? n switch
            {
                0=>(0f,.17f,0), 1=>(.17f,.39f,0), 2=>(.39f,.64f,0),
                3=>(.64f,.84f,0), _=>(.84f,1f,0)
            } : n switch
            {
                0=>(0f,.30f,0), 1=>(.30f,.73f,0), 4=>(.73f,1f,0),
                2=>(0f,.54f,1), _=>(.54f,1f,1)
            };
            var style=new Dictionary<string,string>(text){{"TextPadding","4 0 4 0"}};
            if(pane<800) style["FontName"]="Kenshi_StandardFont_MediumSmall";
            string key="Slot_"+id;
            TabButton(key,title,new(right+start*pane,tabTop+40*row,(end-start)*pane-3,38),on,style);
        }
        Tab(picker.ArmorSlot,"Armor",0,!picker.Single && picker.Armor);
        Tab("back","Weapons",1,!picker.Single && picker.Weapons);
        Tab(BagSlot,"Backpacks",2,!picker.Single && slot==BagSlot);
        Tab("supplies","Supplies",3,picker.Supplies);
        Tab("stats","Stats",4,picker.StatsTab);
        float y0=tabTop+(stacked?84:44);
        float targetY=y0;
        bool checkedGear=!picker.Single && picker.Checks>0;
        bool fits=picker.Blocked<0 && picker.StatProblem==null;
        __1.Add(new UiControl(StartButton,"Button",new(right+pane*.38f,bottom-52,pane*.62f,42),
            "Start Game",StartButton,fits?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin",fits,text,
            Vector4.Zero,fits?amber:muted,HoverColour:Vector4.One,DisabledColour:muted,Pickable:fits));
        var undoEnabled=!picker.StatsTab && picker.CanUndo;
        __1.Add(new UiControl("BuilderUndo","Button",new(right,bottom-52,pane*.36f,42),"Undo","BuilderUndo",
            "Kenshi_Button1Skin",undoEnabled,small,Vector4.Zero,new Vector4(.9f,.86f,.77f,1),
            DisabledColour:muted,Pickable:undoEnabled));
        if(picker.StatProblem!=null) Label("InvalidStat",picker.StatProblem,right,bottom-100,pane);
        else if(!fits)
        {
            Label("NoRoom",$"No room for #{picker.Blocked+1} {names[picker.Blocked]}",right,bottom-138,pane);
            Label("Problem",picker.Problem,right,bottom-111,pane);
            Label("Remedy","Reduce quantity or change backpack.",right,bottom-84,pane);
        }

        if(picker.StatsTab)
        {
            Label("Target",$"Editing {names[focus]}  /  {picker.EditedCount} edited",right,y0,pane);
            y0+=32;
        }
        else if(picker.Supplies)
        {
            Label("AssignedCount",$"{picker.TotalAssigned} assigned",right,y0,pane);
            y0+=32;
        }
        else if(picker.Checks>0)
        {
            string noun=picker.Checks==1?"squadmate":"squadmates";
            Label("Target",$"Editing {picker.Checks} checked {noun}",right,y0,pane*.65f);
            y0+=64;
        }
        if(picker.Supplies)
        {
            string[] groups={"Food","Medical","Materials"};
            float cell=pane/3;
            for(int j=0;j<groups.Length;j++)
            {
                var group=groups[j];
                TabButton("SupplyGroup_"+group,group,new(right+j*cell,y0,cell-3,35),
                    !picker.Assigned && picker.SupplyGroup==group,cell-3<165?small:text);
            }
            y0+=42;
        }
        if(picker.Armor)
        {
            string[] slots={"head","armour","shirt","legs","boots"};
            float cell=pane/slots.Length;
            for(int i=0;i<slots.Length;i++)
            {
                string id=slots[i];
                TabButton("Slot_"+id+"_sub",Slots[id],new(right+i*cell,y0,cell-2,34),
                    slot==id,cell-2<165?small:text);
            }
            y0+=42;
        }
        float filter=picker.Single?Math.Max(162,pane*.36f):picker.Weapons?Math.Max(150,pane*.40f):0;
        float searchWidth=pane-filter;
        var statLabel=new Dictionary<string,string>(small){["TextAlign"]="Left VCenter",["FontPixels"]="16",["MinimumTextPixels"]="16",["WordWrap"]="false",["TextPadding"]="0 0 0 0"};
        var editProps=new Dictionary<string,string>{{"FontName","Kenshi_StandardFont_Medium"},{"TextAlign","Left VCenter"},{"TextPadding","6 0 4 0"}};
        if(Searching && Fields.Focus is {} caret)
        {
            editProps["Focused"]="true";
            editProps["CaretIndex"]=caret.Item3.ToString();
            editProps["SelectionStart"]=caret.Item4.ToString();
            editProps["SelectionLength"]=caret.Item5.ToString();
            __1.Add(new UiControl("SearchOutline","Widget",new(right-2,y0-2,searchWidth+4,38),"","","",true,
                text,new Vector4(1,.64f,.15f,1),Pickable:false));
        }
        SearchBox=new UiControl("BuilderSearch","EditBox",new(right,y0,searchWidth,34),
            picker.Query,"BuilderSearch","Kenshi_GenericInputBoxSkin",true,editProps,new Vector4(.13f,.12f,.10f,1),Vector4.One,Pickable:true);
        __1.Add(SearchBox);
        picker.Inputs.Clear();
        // Keep an insertion point visible even when the font has no glyphs to lay out.
        if(Searching && picker.Query.Length==0)
            __1.Add(new UiControl("EmptyCaret","Widget",new(right+7,y0+6,2,22),"","","",true,
                text,new Vector4(1,.84f,.5f,1),Pickable:false));
        if(!Searching && picker.Query.Length==0)
            __1.Add(new UiControl("SearchHint","TextBox",new(right+6,y0,searchWidth-8,34),picker.StatsTab?"Search stats":"Search items","","",true,
                editProps,Vector4.Zero,new Vector4(.94f,.90f,.81f,1),Pickable:false));
        if(picker.Supplies) Button("SupplyGroup_"+(picker.Assigned?picker.SupplyGroup:"Assigned"),
            picker.Assigned?"Show category":"Assigned only",right+pane-filter+4,y0,filter-4,34);
        if(picker.StatsTab) Button("EditedOnly",picker.EditedOnly?"Show all":"Edited only",right+pane-filter+4,y0,filter-4,34);
        if(picker.Weapons) Button("BuilderFilter",picker.Filter,right+pane-filter+5,y0,filter-5,34);
        y0+=42;
        float gradeAnchor=0;
        if(!picker.Single)
        {
        string current=picker.GroupValue(slot);
        string hint=Slots[slot]+"  /  "+current;
        float header=pane<500?44:35;
        var compact=new Dictionary<string,string>{{"FontName","Kenshi_StandardFont_MediumSmall"},{"TextAlign","Left VCenter"},{"WordWrap","true"}};
        __1.Add(new UiControl("CurrentGear","TextBox",new(right+3,y0,pane-116,header),hint,"","",true,compact,
            Vector4.Zero,new Vector4(1,.86f,.61f,1),Pickable:false));
        bool canClear=!picker.Protected && current!="None";
        __1.Add(new UiControl("BuilderNone","Button",new(right+pane-108,y0,108,header),"Clear slot",
            "BuilderNone","Kenshi_Button1Skin",canClear,small,Vector4.Zero,canClear?Vector4.One:muted,
            DisabledColour:muted,Pickable:canClear));
        y0+=header+4;
        if(picker.Armor || picker.Weapons)
        {
            var (quality,enabled)=picker.GradeControl();
            // Exo 2 has no down-triangle glyph. Reserve a separate gutter for it.
            string title="Quality: "+(pane<460 && quality.Length>18?quality.Replace(" / "," /\n"):quality);
            float qh=pane<460?48:38;
            var qStyle=new Dictionary<string,string>(compact){{"TextPadding","8 0 30 0"},{"FontPixels","15"}};
            if(quality=="Fixed")
                __1.Add(new UiControl("Quality","TextBox",new(right,y0,pane,qh),title,"","",true,
                    qStyle,Vector4.Zero,new Vector4(.92f,.87f,.76f,1),Pickable:false));
            else
                __1.Add(new UiControl("Quality","Button",new(right,y0,pane,qh),title,"Quality",
                    picker.PickingGrade?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin",enabled,qStyle,
                    Vector4.Zero,enabled?Vector4.One:muted,DisabledColour:muted,Pickable:enabled));
            if(enabled) for(int d=0;d<6;d++)
                __1.Add(new UiControl("QualityArrow"+d,"Widget",new(right+pane-23+d,y0+qh/2-3+d,12-d*2,1),"","","",
                    true,text,new Vector4(1,.85f,.58f,1),Pickable:false));
            y0+=qh+4;
            gradeAnchor=y0;
        }
        }
        const float inputWidth=126;
        int gridColumns=pane>=1260?2:1;
        float cellWidth=(pane-44)/gridColumns;
        picker.Bars.Clear();
        if(picker.StatsTab) picker.LayoutStats(gridColumns);
        float inspection=picker.Weapons?Math.Clamp(pane/8+12,54,108):0;
        float footer=fits && !picker.Single?60:fits || picker.StatProblem!=null?104:143;
        float space=bottom-footer-y0-inspection;
        picker.ListBounds=new(right,y0,pane,space);
        picker.Visible=Math.Max(1,(int)(space/(picker.StatsTab?46:picker.Single?48:pane<460?44:36)));
        picker.Scroll(0);
        float step=picker.Supplies?48:space/picker.Visible;
        var mouse=(Vector2)AccessTools.Field(player.GetType(),"Mouse").GetValue(player)/scale;
        Pack hoverRow=null;
        string selectedId=picker.SelectedId;

        for(int k=picker.Offset;k<Math.Min(picker.Offset+picker.Visible,picker.RowTotal);k++)
        {
            float y=y0+(k-picker.Offset)*step;
            if(picker.StatsTab)
            {
                var (heading,statCells)=picker.Grid[k];
                if(heading!=null)
                {
                    Art("GroupFrame"+k,"Kenshi_FloatingPanelThinSkin",new(right,y+2,pane-46,step-4));
                    Label("Group"+k,heading,right,y+(step-28)/2,pane-46);
                    continue;
                }
                for(int col=0;col<statCells.Length;col++)
                {
                var cell=statCells[col];
                float x=right+col*cellWidth,resetX=x+cellWidth-120,inputX=resetX-inputWidth-8;
                float nameWidth=Math.Min(284,cellWidth*.39f);
                var skill=Enum.Parse<Stat>(cell.Id);
                string field=picker.Field(skill),draft=picker.Draft(skill);
                float cy=y+(step-34)/2;
                bool invalid=draft!="" && !Picker.Valid(draft);
                __1.Add(new UiControl("Name_"+cell.Id,"TextBox",new(x+4,y,nameWidth-4,step),
                    cell.Label,"","",true,statLabel,Vector4.Zero,new Vector4(.895f,.86f,.81f,1),Pickable:false));
                float bx=x+nameWidth+8,bw=inputX-bx-10;
                var sliderRect=new UiRect(bx,cy,bw,34);
                picker.Bars[skill]=sliderRect;
                float slide=8+(bw-16)*picker.SliderPosition(skill);
                Art("StatBar_"+cell.Id,"Kenshi_FloatingPanelThinSkin",new(bx,cy+10,bw,14));
                __1.Add(new UiControl("Fill_"+cell.Id,"Widget",new(bx+4,cy+15,slide-4,4),"","","",true,text,
                    draft==""?new Vector4(.58f,.53f,.43f,1):new Vector4(.95f,.68f,.27f,1),Pickable:false));
                float knob=bx+slide-8;
                bool hot=picker.Sliding is {} drag ? drag.skill==skill :
                    mouse.X>=knob && mouse.X<knob+16 && mouse.Y>=cy && mouse.Y<cy+34;
                // Retain the original 8px inset and 16px thumb travel at each stop.
                var rim=hot?new Vector4(1,.65f,.15f,1):new Vector4(.92f,.88f,.74f,1);
                __1.Add(new UiControl("Rim_"+cell.Id,"Widget",new(knob,cy,16,34),"","","",true,text,rim,Pickable:false));
                Art("Knob_"+cell.Id,"Kenshi_SliderButtonSkin",new(knob+2,cy+2,12,30));
                var props=new Dictionary<string,string>{{"FontName","Kenshi_StandardFont_Medium"},{"TextAlign","Left VCenter"},{"TextPadding","6 0 4 0"}};
                bool active=Fields.Focus?.Item2==field;
                bool edited=draft!="" && !invalid;
                string shown=active?Fields.GetText("editor",field):draft!=""?draft:picker.BaseValue(skill);
                if(active && Fields.Focus is {} pos)
                {
                    props["Focused"]="true";
                    props["CaretIndex"]=pos.Item3.ToString();
                    props["SelectionStart"]=pos.Item4.ToString();
                    props["SelectionLength"]=pos.Item5.ToString();
                }

                    __1.Add(new UiControl("Outline_"+cell.Id,"Widget",new(inputX-2,cy-2,inputWidth+4,38),"","","",true,
                        text,invalid?new Vector4(1,.2f,.1f,1):active?new Vector4(1,.74f,.27f,1):edited?new Vector4(.88f,.56f,.18f,1):new Vector4(.52f,.46f,.35f,1),Pickable:false));
                var input=new UiControl(field,"EditBox",new(inputX,cy,inputWidth,34),shown,field,"Kenshi_EditBoxEmptySkin",
                    true,props,edited?new Vector4(.23f,.16f,.08f,1):new Vector4(.13f,.12f,.10f,1),
                    edited?new Vector4(1,.8f,.45f,1):Vector4.One,Pickable:true);
                __1.Add(input);
                picker.Inputs.Add(input);
                if(shown=="" && active) __1.Add(new UiControl("StatCaret","Widget",new(inputX+6,cy+6,2,22),
                    "","","",true,text,new Vector4(1,.84f,.5f,1),Pickable:false));
                string reset="Reset_"+field;
                bool canReset=draft!="";
                __1.Add(new UiControl(reset,"Button",new(resetX,cy,112,34),"Reset",reset,"Kenshi_Button1Skin",
                    canReset,small,Vector4.Zero,canReset?new Vector4(1,.95f,.81f,1):new Vector4(.73f,.70f,.63f,1),
                    HoverColour:canReset?Vector4.One:null,Pickable:true));
                }
                continue;
            }
            var opt=picker.Options[k];
            if(!picker.Single && !picker.PickingGrade && !picker.Dragging && mouse.X>=right && mouse.X<right+pane-40 && mouse.Y>=y && mouse.Y<y+step)
            {
                if(picker.Weapons) picker.Inspected=opt;
                hoverRow=opt;
            }
            bool selected=selectedId==opt.Id;
            if(selected)
                __1.Add(new UiControl("Selected_"+k,"Widget",new(right,y,pane-41,step-2),"","","",true,
                    text,new Vector4(.54f,.35f,.12f,1),Pickable:false));
            float tile=picker.Single?step-3:Math.Min(43,step-3);
            var area=new UiRect(right,y,tile,step-3);
            Backdrop("SlotBase"+k,area);
            Icon("GearIcon"+k,opt.Id,area,WeaponGrade(opt.Id));
            if(picker.Supplies)
            {
                int amount=picker.Quantity(opt.Id);
                float size=Math.Min(40,pane*.09f),controls=right+pane-40-size*3;
                __1.Add(new UiControl("SupplyName"+k,"TextBox",new(right+tile+4,y,controls-right-tile-6,step-3),
                    opt.Label,"","",true,itemText,Vector4.Zero,Vector4.One,Pickable:false));
                float cy=y+(step-size)/2;
                Button("Minus_"+k,"-",controls,cy,size,size,amount>0);
                Label("Qty"+k,amount.ToString(),controls+size,y+(step-28)/2,size);
                Button("Plus_"+k,"+",controls+2*size,cy,size,size,picker.Blocked!=focus);
                continue;
            }
            Button("IconHit"+k,"",area.X,area.Y,area.Width,area.Height,true,"");
            float tx=right+tile+4,tw=pane-tile-46;
            string rowId="BuilderBag"+k;
            __1.Add(new UiControl(rowId,"Button",new(tx,y,tw,step-2),opt.Label,
                rowId,selected?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin",true,itemText,Vector4.Zero,
                selected?new Vector4(1,.83f,.49f,1):Vector4.One,Pickable:true));
            if(selected)
                __1.Add(new UiControl("EquippedMark"+k,"Widget",new(right,y,5,step-2),"","","",true,
                    text,new Vector4(1,.68f,.23f,1),Pickable:false));
        }
        if(picker.Weapons && picker.Options.Length>0)
        {
            // Reuse the inventory renderer's whole mesh image. Hover never applies equipment.
            var item=picker.Inspected??picker.Options[picker.Offset];
            float y=y0+space+4;
            Backdrop("InspectionFrame",new(right,y,pane,inspection-4));
            Icon("InspectionImage",item.Id,new(right+8,y+3,pane-16,inspection-10),WeaponGrade(item.Id));
        }
        if(picker.StatsTab) picker.Inputs.Add(SearchBox);
        if(checkedGear)
        {
            string count=picker.FitText(hoverRow?.Id??selectedId);
            if(count!="") __1.Add(new UiControl("GroupFit","TextBox",new(right+pane*.65f,targetY,pane*.35f,28),
                count,"","",true,small,Vector4.Zero,amber,Pickable:false));
            if(picker.Feedback!="") __1.Add(new UiControl("GearResult","TextBox",
                new(right,targetY+32,pane,28),picker.Feedback,"","",true,small,Vector4.Zero,amber,Pickable:false));
        }
        if(picker.Options.Length==0) Label("Empty",picker.StatsTab?"No matching stats":picker.Supplies && picker.Assigned && picker.Query==""?"No assigned supplies":!picker.Single && picker.AllProtected?"Slot protected":!picker.Single && string.IsNullOrWhiteSpace(picker.Query)?"No compatible items":"No matching items",right,y0+16,pane);
        int limit=picker.Limit;
        if(limit>0)
        {
            float ratio=picker.Dragging?picker.DragFraction:(float)picker.Offset/limit;
            (picker.Track,picker.Thumb)=Scrollbar("",right+pane-24,y0,space-3,
                (float)picker.Visible/picker.RowTotal,ratio);
        }
        if(fits && picker.Single) Label("Feedback",picker.StatsTab?"Amber values are edited. Reset restores the generated value.":picker.Supplies?(picker.Assigned?"Assigned only  /  All categories":"Backpack: "+picker.Loadout(focus,BagSlot)):"",
            right,bottom-92,pane);
        if(!picker.Single)
        {
            if(picker.PickingGrade)
            {
                // Keep the list and scroll position underneath the drop-down.
                float mw=Math.Min(Math.Max(465,pane),width-48),mx=right+pane-mw;
                const int lineHeight=37;
                float roomBelow=height-gradeAnchor-16,roomAbove=gradeAnchor-56;
                bool above=roomAbove>roomBelow && roomBelow<Math.Min(8,picker.GradeOptions.Length)*lineHeight+12;
                int count=picker.GradeOptions.Length;
                picker.GradeVisible=Math.Clamp((int)(((above?roomAbove:roomBelow)-12)/lineHeight),1,Math.Min(10,count));
                picker.ScrollGrades(0);
                float mh=picker.GradeVisible*lineHeight+12,my=above?gradeAnchor-54-mh:gradeAnchor;
                picker.GradeMenu=new(mx,my,mw,mh);
                __1.Add(new UiControl("QualityMenu","Widget",picker.GradeMenu,"","","",true,text,new Vector4(.085f,.078f,.067f,1),Pickable:true));
                float menuRow=mw-12-(count>picker.GradeVisible?42:0);
                string activeGrade=picker.GradeControl().label;
                for(int n=0;n<picker.GradeVisible;n++)
                {
                    int idx=n+picker.GradeOffset;
                    var option=picker.GradeOptions[idx];
                    float gy=my+6+n*lineHeight;
                    string id="Grade_"+idx;
                    var style=new Dictionary<string,string>{{"TextAlign","Left VCenter"},{"TextPadding","10 0 4 0"},{"FontName","Kenshi_StandardFont_MediumSmall"}};
                    __1.Add(new UiControl(id,"Button",new(mx+6,gy,menuRow,lineHeight-2),option.Label,id,
                        option.Label==activeGrade?"Kenshi_SquadTabButton1Skin":"Kenshi_Button1Skin",true,style,Vector4.Zero,Pickable:true));
                    if(mouse.X>=mx+6 && mouse.X<mx+6+menuRow && mouse.Y>=gy && mouse.Y<gy+lineHeight) hoverRow=option;
                }
                if(count>picker.GradeVisible)
                {
                    Button("Grade_Up","^",mx+mw-44,my+6,38,34,picker.GradeOffset>0);
                    Button("Grade_Down","v",mx+mw-44,my+mh-40,38,34,picker.GradeOffset+picker.GradeVisible<count);
                }
            }
        }
        if(scale!=1)
            for(int i=0;i<__1.Count;i++) __1[i]=ScreenControl(__1[i],scale);
        // Native inventory tooltips already use screen coordinates.
        if(!picker.Single) GearTooltip(picker,hoverRow,__1,mouse*scale);
    }
}























