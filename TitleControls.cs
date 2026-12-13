// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace CustomStartBuilder;

// These two title-screen integrations are specific to 0.27.0. Other screens
// keep the game's own scroll handling and unmodified controls.
internal static class TitleControls
{
    internal static SpawnMap ActiveMap;
    internal static Vector2 Mouse => current == null ? new(-1,-1) : (Vector2)mouse.GetValue(current);
    static object current;
    static FieldInfo mouse, screens, keyFocus, width;
    static PropertyInfo menu;
    static MethodInfo hover;
    static Vector4 ink, light;

    internal static void Install(Harmony harmony)
    {
        var player = typeof(UiHost).Assembly.GetType("Meitou.Game.PlayerInterface",true);
        mouse = AccessTools.Field(player,"Mouse"); width = AccessTools.Field(player,"Width");
        screens = AccessTools.Field(player,"FaithfulScreens");
        keyFocus = AccessTools.Field(typeof(MyGuiScreenHost),"_keyButton");
        menu = AccessTools.Property(player,"TitleMenu");
        hover = AccessTools.Method(menu.PropertyType,"TitleHover");
        ink = (Vector4)AccessTools.Field(menu.PropertyType,"InkMain").GetValue(null);
        light = (Vector4)AccessTools.Field(menu.PropertyType,"InkLight").GetValue(null);
        harmony.Patch(AccessTools.Method(player,"UiScroll"),
            prefix:new HarmonyMethod(typeof(TitleControls),nameof(Scroll)));
        harmony.Patch(AccessTools.Method(player,"AddModScreenControls"),
            prefix:new HarmonyMethod(typeof(TitleControls),nameof(Before)),
            postfix:new HarmonyMethod(typeof(TitleControls),nameof(Decorate)));
    }

    static void Before(object __instance,string __0)
    {
        if (__0!="title") return;
        current=__instance;
        ActiveMap=null;
    }

    static bool Scroll(object __instance, Vector2 __0, float __1, ref bool __result)
    {
        if (ActiveMap==null || __instance!=current || __1==0) return true;
        var gui=(MyGuiScreenHost)screens.GetValue(__instance);
        var hit=gui.HitTest(__0);
        if (hit is not { } h || h.Item1!="title" ||
            !h.Item2.Name.EndsWith("/CustomStartBuilder:map",StringComparison.Ordinal)) return true;
        ActiveMap.Wheel(__0,__1);
        __result=true;
        return false;
    }

    // Keep the registered names, actions and edit state from UiHost.
    static void StyleSetup(List<UiControl> controls)
    {
        const string prefix="CustomStartBuilder:NewGameButton/CustomStartBuilder:";
        bool map=controls.Any(c=>c.Name==prefix+"panel");
        if(!map && !controls.Any(c=>c.Name==prefix+"builder")) return;
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if(!c.Name.StartsWith(prefix,StringComparison.Ordinal)) continue;
            string key=c.Name.Substring(prefix.Length);
            // Leave all map imagery, markers and hit targets intact.
            if(map && key is not ("panel" or "title" or "status" or "reset" or "confirm" or "return")) continue;
            bool field=key is "party" or "cats", button=key is "edit" or "close" or "start" or "reset" or "confirm" or "return";
            bool secondary=key is "coordinates" or "limit" or "status";
            string skin=key switch {
                "builder" or "panel"=>"Kenshi_FloatingPanelSkin",
                "details"=>"Kenshi_GenericTextBoxSkin",
                _ when button=>"Kenshi_Button1Skin",
                _ when field=>"Kenshi_EditBoxEmptySkin",
                _=>"Kenshi_TextBoxEmptySkin"
            };
            var props=new Dictionary<string,string>(c.Properties)
            {
                ["FontName"]=key switch {
                    "heading" or "title"=>"Kenshi_PaintedTextFont_Large",
                    "party" or "cats"=>"Kenshi_StandardFont_Large",
                    _ when secondary=>"Kenshi_StandardFont_MediumSmall",
                    _=>"Kenshi_StandardFont_Medium"
                },
                ["TextAlign"]=button || key is "heading" or "status" ? "Center" : "Left VCenter",
                ["TextPadding"]=field?"12 0 8 0":"4 0 4 0"
            };
            if(key=="feedback") props["WordWrap"]="true";
            // Frame the real overlay edit. Its caret and selection remain native.
            if(field)
            {
                var r=c.Bounds;
                bool focused=current!=null && ((MyGuiScreenHost)screens.GetValue(current)).Focus is {} focus
                    && focus.Item1=="ui-overlay" && focus.Item2==c.Name;
                controls.Insert(i++,new UiControl("CustomStartFieldFrame"+key,"Widget",
                    new(r.X-2,r.Y-2,r.Width+4,r.Height+4),"","","",true,new Dictionary<string,string>(),
                    focused?new Vector4(.97f,.71f,.32f,1):new Vector4(.33f,.28f,.23f,1),Pickable:false));
            }
            controls[i]=c with {
                Skin=skin, Properties=props, TextScale=null,
                Background=field?new Vector4(.12f,.11f,.09f,1):Vector4.Zero,
                TextColour=field || button?c.TextColour:
                    key=="feedback"?new Vector4(1,.75f,.5f,1):
                    secondary?new Vector4(.84f,.80f,.71f,1):new Vector4(.96f,.90f,.76f,1),
                HoverColour=null,ActiveColour=null,DisabledColour=null
            };
            if(key=="details")
            {
                // Keep the native bevel, darken only the paper under the cream labels.
                var r=c.Bounds;
                controls.Insert(++i,new UiControl("CustomStartPaper","Widget",
                    new(r.X+10,r.Y+10,r.Width-20,r.Height-20),"","","",true,new Dictionary<string,string>(),
                    new Vector4(.09f,.08f,.07f,.52f),Pickable:false));
            }
        }
    }

    const string CompactPlate="CustomStartBuilder.MenuPlate";
    const string CompactHover="CustomStartBuilder.MenuHover";
    static float plateScale;
    static object platePainter;

    // TitleMenu.MenuArtReady in 0.27.0 uses a generated plate, not a scalable
    // MyGUI skin. Generate both states at their final dimensions with the same
    // source, corner scale and brightness. Never modify the game's textures.
    static bool PreparePlates(object player,UiRect bounds)
    {
        var painter=AccessTools.Field(player.GetType(),"UiPainter").GetValue(player);
        if(painter==null) return false;
        var type=painter.GetType();
        float scale=(float)AccessTools.Property(menu.PropertyType,"MenuScale").GetValue(menu.GetValue(player));
        if(platePainter==painter && plateScale==scale)
        {
            var has=AccessTools.Method(type,"HasTexture");
            if((bool)has.Invoke(painter,new object[]{CompactPlate}) &&
               (bool)has.Invoke(painter,new object[]{CompactHover})) return true;
        }
        var atlas=AccessTools.Method(player.GetType(),"UiAtlas").Invoke(player,null);
        if(atlas==null) return false;
        var plate=AccessTools.Method(type.Assembly.GetType("Meitou.Game.Ui.MenuArt"),"Plate");
        var upload=AccessTools.Method(type,"SetImage");
        int w=(int)MathF.Round(bounds.Width),h=(int)MathF.Round(bounds.Height);
        void Build(string key,float brightness)
        {
            var image=plate.Invoke(null,new object[]{atlas,new UiRect(612,766,118,45),w,h,scale,brightness});
            upload.Invoke(painter,new object[]{key,image,false});
        }
        Build(CompactPlate,.7f);
        Build(CompactHover,.85f);
        platePainter=painter;
        plateScale=scale;
        return true;
    }

    static void Decorate(object __instance,string __0,List<UiControl> __1)
    {
        if (__0!="title") return;
        int i=__1.FindIndex(c=>c.Name.EndsWith("/CustomStartBuilder:open",StringComparison.Ordinal));
        if (i<0) { StyleSetup(__1); return; }
        var custom=__1[i];
        var source=__1.FirstOrDefault(c=>c.Name=="NewGameButton");
        if (source==null) return;
        var a=source.Bounds;
        var load=__1.FirstOrDefault(c=>c.Name=="LoadGameButton");
        float gap=load==null ? 10 : Math.Clamp(load.Bounds.Y-a.Y-a.Height,4,a.Height);
        float x=custom.Bounds.X<a.X ? a.X-a.Width-gap : a.X+a.Width+gap;
        if (x<0 || x+a.Width>(int)width.GetValue(__instance)) x=custom.Bounds.X;
        var bounds=a with { X=x, Width=a.Width*.45f };
        var props=new Dictionary<string,string>(source.Properties ?? new Dictionary<string,string>());
        if (custom.Properties.TryGetValue("ModOwner",out var owner)) props["ModOwner"]=owner;
        props["Caption"]="CUSTOM START";
        props.Remove("DefaultAction");
        var plate=__1.FirstOrDefault(c=>c.Name.StartsWith("MeitouMenuPlate",StringComparison.Ordinal)
            && !c.Name.StartsWith("MeitouMenuPlateHover",StringComparison.Ordinal) && c.Bounds==a);
        if(plate!=null && !PreparePlates(__instance,bounds)) plate=null;
        if(plate==null)
        {
            props["FontPixels"]=Math.Clamp((int)(bounds.Width/7),12,18).ToString();
            props["WordWrap"]="true";
            props["TextPadding"]="3 0 3 0";
        }
        // Use the original hit control and font properties, but keep our own
        // registered action, focus identity and enabled state.
        __1[i]=source with { Name=custom.Name, Bounds=bounds, Clip=custom.Clip,
            Caption=plate==null ? "CUSTOM START" : "", Properties=props,
            Action=custom.Action, Argument=custom.Argument, Enabled=true, Pickable=true };
        if (plate==null) return;

        string suffix=plate.Name.Substring("MeitouMenuPlate".Length);
        var gui=(MyGuiScreenHost)screens.GetValue(__instance);
        bool focused=gui.FocusRing && keyFocus.GetValue(gui) is ValueTuple<string,string> key
            && key.Item1=="title" && key.Item2==custom.Name;
        bool hot=focused || bounds.Contains(Mouse.X,Mouse.Y);
        float amount=(float)hover.Invoke(menu.GetValue(__instance),new object[]{custom.Name,hot});
        void Layer(UiControl c,string role)
        {
            __1.Insert(i++,c with { Name="CustomStartArt"+role,
                Bounds=role is "Plate" or "Hover" ? bounds : c.Bounds, Clip=bounds, Pickable=false });
        }
        Layer(plate with { Properties=new Dictionary<string,string>(plate.Properties)
            { ["ImageTexture"]=CompactPlate } },"Plate");
        if (amount>0)
        {
            var p=new Dictionary<string,string>(plate.Properties)
            {
                ["ImageTexture"]=CompactHover,
                ["Colour"]=FormattableString.Invariant($"1 1 1 {amount}")
            };
            Layer(plate with { Properties=p },"Hover");
        }
        var icon=__1.FirstOrDefault(c=>c.Name=="MeitouMenuIcon"+suffix);
        var label=__1.FirstOrDefault(c=>c.Name=="MeitouMenuLabel"+suffix);
        // The standard Exo 2 face advances 7.22 em for CUSTOM START.
        // Center the visible group, independently of the native plate and hit area.
        float iconWidth=icon?.Bounds.Width??0, iconGap=icon==null?0:bounds.Height*.16f;
        int pixels=Math.Clamp((int)MathF.Round(bounds.Height*.36f),10,32);
        float captionWidth=Math.Min(bounds.Width-iconWidth-iconGap,7.22f*pixels);
        float groupLeft=x+(bounds.Width-iconWidth-iconGap-captionWidth)/2;
        float middle=bounds.Y+bounds.Height/2;
        if(icon!=null)
        {
            var p=new Dictionary<string,string>(icon.Properties)
            { ["Colour"]=FormattableString.Invariant($"1 1 1 {.8f+.2f*amount}") };
            Layer(icon with { Properties=p, Bounds=icon.Bounds with {
                X=groupLeft, Y=middle-icon.Bounds.Height/2 } },"Icon");
        }
        if(label!=null)
        {
            // Symmetric extra space for glyph rounding, keeping the same center.
            float slack=Math.Min(3,groupLeft-x);
            var area=bounds with { X=groupLeft+iconWidth+iconGap-slack, Width=captionWidth+2*slack };
            var face=new Dictionary<string,string>(label.Properties)
            {
                ["TextAlign"]="Center", ["TextPadding"]="0 0 0 0",
                ["FontPixels"]=pixels.ToString(), ["MinimumTextPixels"]=pixels.ToString(), ["WordWrap"]="false"
            };
            Layer(label with { Caption="CUSTOM START",Bounds=area,Properties=face,
                TextColour=Vector4.Lerp(ink,light,amount) },"Label");
        }
    }
}

