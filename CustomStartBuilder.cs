// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using Meitou.Simulation.Population;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.Gameplay;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace CustomStartBuilder;

public sealed class BuilderMod : IMod
{
    public void Initialize(ModContext context)
    {
        Spawn.Install(context.Harmony, context.Log);
        TitleControls.Install(context.Harmony);
        context.AddUi(new TitleBuilder(NewGameStart.LoadAll(context.Data).Find(s => s.Id == Spawn.Wanderer), context.Population));
    }
}

public sealed class TitleBuilder(NewGameStart template, PopulationData data) : IUiExtension
{
    public string Id => "CustomStartBuilder";

    internal static UiPlacement Box(float x, float y, float width, float height) =>
        new(new(width, 0), new(height, 0), new(x, 0), new(y, 0));

    public void Register(UiRegistration ui)
    {
        string background = ui.RegisterStyle("background", new UiStyle
        {
            Background = new(0.08f, 0.08f, 0.07f, 0.97f)
        });
        string control = ui.RegisterStyle("control", new UiStyle
        {
            Background = new(0.32f, 0.25f, 0.16f, 1),
            Hover = new(0.46f, 0.36f, 0.22f, 1),
            Text = new(1, 1, 1, 1)
        });
        // Resolve the artwork relative to Kenshi/mods/<mod> when installed.
        var folder = Path.GetDirectoryName(typeof(TitleBuilder).Assembly.Location);
        string artwork = Path.GetFullPath(Path.Combine(folder ?? ".", "..", "..", "data", "gui", "gfx", "GUI_Map.dds"));
        if (!File.Exists(artwork) && Environment.GetEnvironmentVariable("KENSHI_PATH") is { Length: > 0 } root)
            artwork = Path.Combine(root, "data", "gui", "gfx", "GUI_Map.dds");
        var pinStyle = ui.RegisterStyle("pin", new UiStyle { Background = new(1,.22f,.05f,1) });
        var outline = ui.RegisterStyle("outline", new UiStyle { Background = new(.08f,.04f,.02f,1) });
        var inactive = ui.RegisterStyle("inactive", new UiStyle
        {
            Background = new(.17f,.17f,.16f,1), Text = new(.68f,.68f,.65f,1),
            Disabled = new(.17f,.17f,.16f,1)
        });
        int limit = Spawn.PartyLimit(data);
        string party = "1", cats = (template?.Money ?? 0).ToString(CultureInfo.InvariantCulture);
        string changeParty = ui.RegisterAction("changeParty", e => party = e.Text);
        string changeCats = ui.RegisterAction("changeCats", e => cats = e.Text);

        string Validate(out int size, out int money)
        {
            money = 0;
            if (!int.TryParse(party,NumberStyles.None,CultureInfo.InvariantCulture,out size)
                || size < 1 || size > limit)
                return $"Party Size must be a whole number from 1 to {limit}.";
            if (!Regex.IsMatch(cats, @"\A(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)\z")
                || !int.TryParse(cats.Replace(",",""),NumberStyles.None,CultureInfo.InvariantCulture,out money))
                return "Starting Cats must be 0 to 2,147,483,647.";
            return "";
        }

        bool open = false, picking = false;
        Vector2? draft = null;
        Vector2? pin = null;
        var camera = new SpawnMap(data,ui);
        string reset = ui.RegisterAction("reset", _ => camera.Reset());
        string error = "";
        string show = ui.RegisterAction("show", _ =>
        {
            open = true; picking = false;
            party = "1";
            cats = (template?.Money ?? 0).ToString(CultureInfo.InvariantCulture);
            error = !File.Exists(artwork) ? "Map artwork unavailable." :
                template == null ? "Wanderer start missing." : "";
        });
        string back = ui.RegisterAction("back", _ => open = false);
        string edit = ui.RegisterAction("edit", _ =>
        {
            camera.Reset();
            draft = pin;
            picking = true;
        });
        string cancel = ui.RegisterAction("cancel", _ =>
        {
            draft = null;
            picking = false;
        });
        string confirm = ui.RegisterAction("confirm", _ =>
        {
            if (!picking || draft is not Vector2 selected) return;
            pin = selected;
            Spawn.Failure = null;
            picking = false;
        });
        string pick = ui.RegisterAction("pick", e =>
        {
            if (picking && camera.Pointer(e) is Vector2 position) draft=position;
        });
        string begin = ui.RegisterAction("begin", _ =>
        {
            if (pin is not Vector2 point || template == null || !open || picking) return;
            if (Validate(out int size, out int money).Length != 0) return;
            try { Spawn.Launch(template, point, data, size, money); open = false; }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
        });
        UiNode Button(string key,string text,string action,float x,float y,float w,bool enabled=true) =>
            new(ui.Key(key),UiNodeKind.Button)
            { Placement=Box(x,y,w,38), Text=text, Enabled=enabled, Action=enabled?action:"", Style=enabled?control:inactive };
        UiNode Label(string key,string text,float y,float w) =>
            new(ui.Key(key),UiNodeKind.Label)
            { Placement=Box(12,y,w,30), Text=text, TextColour=Vector4.One };

        UiNode Field(string key,string value,string action,float y,float width) =>
            new(ui.Key(key),UiNodeKind.TextBox)
            {
                Placement=Box(36,y,width-72,44), Text=value, Style=control,
                Action=action, Pickable=true, MaxLength=32
            };

        ui.AddScreenControls("title", "NewGameButton", UiAnchorPlacement.Right, context =>
        {
            TitleControls.ActiveMap = picking && open ? camera : null;
            var a = context.Anchor;
            var v = context.Frame.Viewport;
            float right = a.X + a.Width;
            if (!open)
                return new UiNode(ui.Key("open"),UiNodeKind.Button)
                {
                    Text="CUSTOM START", Action=show, Style=control,
                    Placement=Box(right+a.Width+10<=v.Width ? 10 : -2*a.Width-10,0,a.Width*.45f,a.Height)
                };

            if (!picking)
            {
                float width=MathF.Min(556,v.Width-32), height=MathF.Min(536,v.Height-24);
                float inner=width-72, footer=height-74;
                var builder=new UiNode(ui.Key("builder"),UiNodeKind.Panel)
                {
                    Style=background, Placement=Box((v.Width-width)/2-right,(v.Height-height)/2-a.Y,width,height),
                    Pickable=true
                };
                var form=builder.Children;
                void Line(string key,string caption,float y,float h=28) =>
                    form.Add(new UiNode(ui.Key(key),UiNodeKind.Label)
                    { Placement=Box(36,y,inner,h),Text=caption,TextColour=Vector4.One,Pickable=false });

                Line("heading","Custom Start",34,38);
                form.Add(new UiNode(ui.Key("details"),UiNodeKind.Panel)
                { Placement=Box(18,106,width-36,footer-116),Style=background,Pickable=false });
                form.Add(new UiNode(ui.Key("location"),UiNodeKind.Label)
                {
                    Placement=Box(36,122,inner-182,32),Text=pin is Vector2 point
                        ? camera.Location(point) : "No spawn selected",TextColour=Vector4.One
                });
                form.Add(Button("edit",pin.HasValue?"Change Spawn":"Pick Spawn",edit,width-206,120,170,error.Length==0));
                Line("coordinates",error.Length>0 ? error : pin is Vector2 saved
                    ? FormattableString.Invariant($"X {saved.X:R}     Z {saved.Y:R}") : "Choose a point on the map",160);
                Line("partyLabel","Party Size (total)",202);
                form.Add(Field("party",party,changeParty,232,width));
                Line("limit",$"1 to {limit} members, including your character",278);
                Line("catsLabel","Starting Cats",316);
                form.Add(Field("cats",cats,changeCats,346,width));
                string issue=Validate(out _,out _);
                Line("feedback",issue,398,36);
                form.Add(Button("close","Back",back,28,footer,130));
                form.Add(Button("start","Create Character",begin,width-264,footer,236,
                    pin.HasValue && error.Length==0 && issue.Length==0));
                return builder;
            }

            float size = MathF.Floor(MathF.Min(880, MathF.Min(v.Width-48,v.Height-148)));
            float left = MathF.Floor((v.Width-size)/2);
            float top = MathF.Floor((v.Height-size-124)/2);
            var rect = new UiRect(left,top+40,size,size);
            var map = camera.View(rect);
            float panelTop=rect.Y-SpawnMap.MapTop;
            var panel = new UiNode(ui.Key("panel"),UiNodeKind.Panel)
            {
                Style=background, Placement=Box(left-12-right,panelTop-a.Y,size+24,size+138)
            };
            var nodes = panel.Children;
            nodes.Add(Label("title",$"Pick Spawn    {camera.Zoom:0.#}x",9,size-148));
            nodes.Add(Button("reset","Reset View",reset,size-132,5,144));
            nodes.Add(Button("return","Back",cancel,12,size+86,128));
            nodes.Add(Button("confirm","Confirm Spawn",confirm,size-188,size+86,200,draft.HasValue));

            // MyGUI skips images during hit testing unless they explicitly opt in.
            nodes.Add(new UiNode(ui.Key("map"),UiNodeKind.Image)
            {
                Image=artwork, Placement=Box(12,SpawnMap.MapTop,size,size), Pickable=true,
                ImageCrop=camera.Crop, Action=pick, Pointer=UiPointerEvents.Drag | UiPointerEvents.Release
            });
            camera.DrawTowns(ui,nodes,map);
            string status = "Click to place a pin. Wheel to zoom. Drag to pan.";
            if (draft is Vector2 p)
            {
                var screen = map.WorldToScreen(p);
                status = $"X {p.X:F0}    Z {p.Y:F0}    /    Search radius 100";
                if (rect.Contains(screen.X,screen.Y))
                {
                    float x = screen.X-left+12, y=screen.Y-panelTop;
                    // Later siblings paint on top. Pass presses through to the image.
                    void Mark(string key,float w,float h,string style) =>
                        nodes.Add(new UiNode(ui.Key(key),UiNodeKind.Panel)
                        {
                            Style=style, Placement=Box(x-w/2,y-h/2,w,h), Pickable=false
                        });
                    Mark("horizontalBorder",32,8,outline);
                    Mark("verticalBorder",8,32,outline);
                    Mark("horizontal",28,4,pinStyle);
                    Mark("vertical",4,28,pinStyle);
                    Mark("marker",6,6,outline);
                }
                else status += "  (off screen)";
            }
            if (!camera.HasTowns) status="Town data unavailable.";
            nodes.Add(Label("status",pin.HasValue && draft==pin ? Spawn.Failure ?? status : status,size+51,size));
            return panel;
        });
    }
}
