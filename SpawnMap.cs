// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation.Population;

namespace CustomStartBuilder;

internal sealed class SpawnMap
{
    // Use the same merged site list as PlayerInterfaceServices.ConnectWorldMap.
    readonly (string Name, Vector2 Position)[] towns;
    readonly string dot, rim, tag;
    public const int MapTop=48;
    UiRect viewport;
    Vector2 origin, down, initial;
    bool pressed, dragged;
    public float Zoom { get; private set; } = 1;
    public bool HasTowns => towns.Length>0;
    public SpawnMap(PopulationData data, UiRegistration ui)
    {
        towns=data.Sites.Where(s=>s.Town?.Type==TownType.Town && !string.IsNullOrWhiteSpace(s.Town.Name))
            .Select(s=>(s.Town.Name,new Vector2(s.Position.X,s.Position.Z))).ToArray();
        dot=ui.RegisterStyle("townDot",new UiStyle{Background=new(1,.88f,.54f,1)});
        rim=ui.RegisterStyle("townRim",new UiStyle{Background=new(.12f,.09f,.06f,1)});
        tag=ui.RegisterStyle("townTag",new UiStyle{Background=new(.08f,.065f,.04f,.93f)});
    }

    public string Location(Vector2 point)
    {
        if(!HasTowns) return "Selected spawn";
        var town=towns.MinBy(t=>Vector2.DistanceSquared(point,t.Position));
        return Vector2.Distance(point,town.Position)<=100 ? town.Name : "Near "+town.Name;
    }

    public void Reset()
    {
        Zoom=1;
        origin=Vector2.Zero;
        pressed=dragged=false;
    }

    public UiWorldMapView View(UiRect rect)
    {
        viewport=rect;
        float side=rect.Width*Zoom;
        return new UiWorldMapView(new(rect.X-origin.X*side,rect.Y-origin.Y*side,side,side),rect,0,1);
    }

    public UiImageCrop? Crop => Zoom==1 ? null :
        UiImageCrop.Uv(origin.X,origin.Y,origin.X+1/Zoom,origin.Y+1/Zoom);

    Vector2 Clamp(Vector2 uv) => Vector2.Clamp(uv,Vector2.Zero,new(1-1/Zoom));
    public void Wheel(Vector2 cursor,float amount)
    {
        if (!viewport.Contains(cursor.X,cursor.Y) || !float.IsFinite(amount)) return;
        if (pressed) { dragged=true; return; }
        var relative=(cursor-new Vector2(viewport.X,viewport.Y))/viewport.Width;
        var anchor=origin+relative/Zoom;
        Zoom=Math.Clamp(Zoom*MathF.Pow(1.5f,Math.Clamp(amount,-3,3)),1,32);
        origin=Clamp(anchor-relative/Zoom);
    }

    // Only a stationary press/release commits a location. A drag remains a
    // drag even when it returns to the starting pixel or hits the map edge.
    public Vector2? Pointer(UiActionContext e)
    {
        switch(e.Kind)
        {
            case UiEventKind.Press:
                down=e.Position;
                initial=origin;
                pressed=viewport.Contains(down.X,down.Y);
                dragged=false;
                break;
            case UiEventKind.Drag when pressed:
                dragged=true;
                origin=Clamp(initial-(e.Position-down)/(viewport.Width*Zoom));
                break;
            case UiEventKind.Release when pressed:
                pressed=false;
                if (!dragged && e.Position==down) return View(viewport).ScreenToWorld(down);
                break;
        }
        return null;
    }

    public void DrawTowns(UiRegistration ui,List<UiNode> nodes,UiWorldMapView view)
    {
        var mouse=TitleControls.Mouse;
        var visible=new List<(int Id,Vector2 Local,float Distance)>();
        for(int i=0;i<towns.Length;i++)
        {
            var p=view.WorldToScreen(towns[i].Position);
            var q=p-new Vector2(viewport.X,viewport.Y);
            if(q.X<4 || q.Y<4 || q.X>viewport.Width-4 || q.Y>viewport.Height-4)continue;
            visible.Add((i,q,Vector2.DistanceSquared(mouse,p)));
            void Point(string key,string style,float size) =>
                nodes.Add(new UiNode(ui.Key(key+i),UiNodeKind.Panel) {
                    Placement=TitleBuilder.Box(q.X+12-size/2,q.Y+MapTop-size/2,size,size),
                    Pickable=false,Style=style });
            Point("townBorder",rim,9);
            Point("town",dot,5);
        }

        var labels=new List<UiRect>();
        foreach(var site in visible.OrderBy(s=>s.Distance))
        {
            if(site.Distance>144 && Zoom<3)continue;
            string name=towns[site.Id].Name;
            float w=Math.Clamp(18+name.Length*9,76,Math.Min(236,viewport.Width));
            float x=Math.Clamp(site.Local.X-w/2,0,viewport.Width-w);
            float y=site.Local.Y<34 ? site.Local.Y+8 : site.Local.Y-32;
            var box=new UiRect(x,y,w,24);
            if(labels.Any(r=>Math.Abs(r.Y-y)<26 && r.X<x+w+3 && x<r.X+r.Width+3))continue;
            if(visible.Any(v=>box.Contains(v.Local.X,v.Local.Y)) && site.Distance>144)continue;
            labels.Add(box);
            var placement=TitleBuilder.Box(x+12,y+MapTop,w,24);
            nodes.Add(new UiNode(ui.Key("tag"+site.Id),UiNodeKind.Panel)
                { Placement=placement, Style=tag, Pickable=false });
            nodes.Add(new UiNode(ui.Key("place"+site.Id),UiNodeKind.Label)
                { Placement=placement,Text=name, TextColour=new Vector4(1,.93f,.76f,1),Pickable=false });
        }
    }
}
