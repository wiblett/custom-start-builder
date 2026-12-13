// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;

namespace CustomStartBuilder;

internal static partial class Spawn
{
    internal const string Wanderer = "1980-gamedata.base";
    const float Radius = 100;
    internal static volatile string Failure;
    static InvalidOperationException Reject(string message)
    {
        Failure = message;
        log(message);
        // The native scene loader rolls back if its world initializer throws.
        return new InvalidOperationException(message);
    }

    static object player;
    static MethodInfo raise;
    static Action<string> log;
    static (string Token, NewGameStart Start)? request;
    static readonly ConditionalWeakTable<NewGameStart, Target> selections = new();
    static readonly ConditionalWeakTable<NewGameStart, object> builderStarts = new();
    static readonly ConditionalWeakTable<World, Target> worlds = new();
    sealed record Target(Vector2 Pin, int Size, int Cats, Meitou.Simulation.Items.ItemFactory Items, Meitou.Data.Gameplay.Combat.CombatDatabase Combat, CharacterId[] Members = null);

    internal static void Install(Harmony harmony, Action<string> report)
    {
        log = report;
        var assembly = typeof(UiHost).Assembly;
        var ui = assembly.GetType("Meitou.Game.PlayerInterface", true);
        raise = AccessTools.Method(ui, "RaiseScreenAction");
        HarmonyMethod Hook(string name) => new(typeof(Spawn), name);
        harmony.Patch(AccessTools.Method(ui, "AddModScreenControls"), prefix: Hook(nameof(Capture)), postfix: Hook(nameof(ReviewControls)));
        harmony.Patch(AccessTools.Method(typeof(NewGameStart), "Find"), prefix: Hook(nameof(Resolve)));
        var launch=assembly.GetType("Meitou.Game.Title.NewGameLaunch",true);
        var callback=launch.GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(t=>AccessTools.GetDeclaredMethods(t)).Single(m=>m.Name=="<HandleNewGame>b__1");
        harmony.Patch(callback,transpiler:Hook(nameof(StartNotice)));
        harmony.Patch(AccessTools.Method(typeof(PopulationSystem), "StartPlayer"),
            prefix: Hook(nameof(Prepare)), postfix: Hook(nameof(Validate)));
        harmony.Patch(AccessTools.Method(typeof(Meitou.Simulation.Editing.CharacterEditing), "EndCreation"),
            postfix: Hook(nameof(EquipAfterCreation)));
        var renderer=assembly.GetType("Meitou.Game.Rendering.Characters.CharacterRenderer",true);
        harmony.Patch(AccessTools.Method(renderer,"GatherPortraitKeys"),prefix:Hook(nameof(RequestFaces)));
        harmony.Patch(AccessTools.Method(renderer,"DrawStage"),prefix:Hook(nameof(PaintFaces)),postfix:Hook(nameof(StageDrawn)));
        var editor = assembly.GetType("Meitou.Game.Editor.CharacterEditorPanel", true);
        var studio=assembly.GetType("Meitou.Game.Editor.CharacterEditorHost",true);
        harmony.Patch(AccessTools.PropertyGetter(studio,"StudioSize"),postfix:Hook(nameof(StageSize)));
        harmony.Patch(AccessTools.PropertyGetter(assembly.GetType("Meitou.Game.Editor.EditorBarScene",true),"EditorBarWanted"),postfix:Hook(nameof(StageOnly)));
        var previews=assembly.GetType("Meitou.Game.Editor.EditorPreviews",true);
        harmony.Patch(AccessTools.Method(previews,"EditorPreview"),prefix:Hook(nameof(PreviewOutfit)));
        harmony.Patch(AccessTools.Method(previews,"EditorPending"),prefix:Hook(nameof(StagePending)));
        // Let the native creation session keep all members supplied by NewGameLaunch.
        harmony.Patch(AccessTools.Method(editor, "ConfirmEditor"), prefix: Hook(nameof(BeforeConfirm)), postfix: Hook(nameof(Confirmed)));
        harmony.Patch(AccessTools.Method(editor, "EditorAction"), prefix: Hook(nameof(ReviewAction)));
        // Intercept above both MyGuiScreenHost.PointerDown overloads and the editor orbit.
        foreach(string action in new[]{"Down","Move","Up"})
            harmony.Patch(AccessTools.Method(ui,"Mouse"+action),prefix:Hook("GearMouse"+action));
        harmony.Patch(AccessTools.Method(ui,"UiScroll"),prefix:Hook(nameof(GearScroll))); harmony.Patch(AccessTools.Method(ui,"UiKey"),prefix:Hook(nameof(SearchKey)));
        harmony.Patch(AccessTools.Method(ui,"UiText"),prefix:Hook(nameof(StatText)));
        harmony.Patch(AccessTools.Method(ui, "EscapeKey"), prefix: Hook(nameof(ReviewEscape)));
    }

    // Only replace the result of the start announcement translation. The
    // selected clone survives Prepare, which consumes its spawn request.
    static IEnumerable<CodeInstruction> StartNotice(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var chosen=AccessTools.Field(original.DeclaringType,"chosen");
        bool announcement=false;
        foreach(var code in instructions)
        {
            yield return code;
            if(code.opcode==OpCodes.Ldstr && (string)code.operand=="Started {1}") announcement=true;
            if(!announcement || code.operand is not MethodInfo {Name:"Tr",DeclaringType.FullName:"Meitou.Localisation.Loc"}) continue;
            announcement=false;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldfld,chosen);
            yield return CodeInstruction.Call(typeof(Spawn),nameof(NoticeText));
        }
    }
    static string NoticeText(string translated,NewGameStart chosen)=>
        chosen!=null && builderStarts.TryGetValue(chosen,out _)?"Custom Start":translated;

    static void Capture(object __instance, string __0)
    {
        if (__0 == "title") player = __instance;
    }

    // Respect both effective client limits, including profiles below the builder ceiling.
    internal static int PartyLimit(PopulationData data) =>
        Math.Min(256, Math.Min(data.Bodies.MaxSquadSize,data.Bodies.MaxFactionSize));

    internal static string Queue(NewGameStart template, Vector2 pin, PopulationData data, int size, int cats)
    {
        Failure = null;
        string token = "CustomStartBuilder." + Guid.NewGuid().ToString("N");
        if (size < 1 || size > PartyLimit(data) || cats < 0)
            throw Reject("Invalid party size or Starting Cats.");
        var links = template.Squad;
        if (size > 1)
        {
            // Keep the original template first. A direct character link appends
            // generated members to that squad using the native loadout factory.
            var record = links.Count == 1 ? data.Db.Find(links[0].Id) : null;
            if (record == null || SquadTemplate.From(record).Leader is not RecordLink leader)
                throw Reject("The Wanderer leader template is unavailable.");
            links = links.Append(leader with { V0 = size - 1 }).ToArray();
        }
        var start = template with { ForceStartPos=true, StartPosition=pin, Money=cats, Squad=links };
        selections.Add(start, new Target(pin,size,cats,data.Items,data.Combat));
        builderStarts.Add(start,new object());
        request = (token, start);
        return token;
    }

    internal static void Launch(NewGameStart template, Vector2 pin, PopulationData data, int size, int cats)
    {
        if (player == null || raise == null) throw new InvalidOperationException("Title screen unavailable.");
        var token = Queue(template, pin, data, size, cats);
        raise.Invoke(player, new object[] { new MyGuiEvent("new-game","BeginButton","new-game",token,0,false) });
    }

    static bool Resolve(string __1, ref NewGameStart __result)
    {
        if (request is not { } r || r.Token != __1) return true;
        request = null;
        __result = r.Start;
        return false;
    }

    static bool Valid(IWalkability nav, Vector2 p) =>
        !nav.AwaitsMesh(p.X,p.Y) && nav.IsWalkable(p.X,p.Y)
        && float.IsFinite(nav.GroundHeight(p.X,p.Y));

    static void Prepare(World __0, ref NewGameStart __1, out Target __state)
    {
        __state = null;
        if (__1 == null || !selections.TryGetValue(__1, out var target)) return;
        var nav = __0.Walkability;
        var pin = target.Pin;
        selections.Remove(__1);
        __state = target;
        if (nav.AwaitsMesh(pin.X,pin.Y))
            throw Reject("Spawn navigation unavailable at pin. Pick another location.");
        if (!WalkableSpots.Closest(nav, pin, Radius, out var spot)
            || Vector2.Distance(spot,pin)>Radius || !Valid(nav,spot))
            throw Reject("No walkable ground within 100 world units of pin.");
        __1 = __1 with { StartPosition = spot };
    }

    static void Validate(World __0, Squad __result, Target __state)
    {
        if (__state == null) return;
        if (__result?.Members.Count != __state.Size || __result.Members.Distinct().Count()!=__state.Size || __0.Player.Money != __state.Cats)
            throw Reject("The starting party or Cats did not match your settings.");
        var target = __state with { Members = __result.Members.ToArray() };
        ArrangeParty(__0,target);
        Check(__0,target,"Spawn");
        worlds.Add(__0,target);
    }

    // Place only during native new-world initialization, before the first tick.
    static void ArrangeParty(World world, Target target)
    {
        if (target.Size == 1) return;
        var nav = world.Walkability;
        var table = world.Characters;
        var leader = table.Previous[target.Members[0].Slot].Position;
        int next = 1;
        for (int ring = 1; ring * 8 <= Radius && next < target.Size; ring++)
        {
            int steps = ring * 6;
            for (int k = 0; k < steps && next < target.Size; k++)
            {
                float angle = MathF.Tau * k / steps;
                var p = new Vector2(leader.X,leader.Z) +
                    new Vector2(MathF.Cos(angle),MathF.Sin(angle)) * (ring * 8);
                if (Vector2.Distance(p,target.Pin)>Radius || !Valid(nav,p)) continue;
                var pos = new Vector3(p.X,nav.GroundHeight(p.X,p.Y),p.Y);
                if (MathF.Abs(pos.Y-leader.Y)>12 || !nav.FindPath(leader,pos).Found) continue;
                int slot = target.Members[next++].Slot;
                table.Place(slot,pos,table.Previous[slot].Yaw,CharacterTask.Idle);
            }
        }
        if (next != target.Size) throw Reject("No room for this party near the pin. Choose another spot.");
    }

    static void Check(World world, Target target, string stage)
    {
        foreach (var id in target.Members)
        {
            if (!world.Characters.IsAlive(id)) throw Reject("Missing party member.");
            var pos = world.Characters.Previous[id.Slot].Position;
            var point = new Vector2(pos.X,pos.Z);
            float distance = Vector2.Distance(point,target.Pin);
            if (!float.IsFinite(distance) || distance > Radius || !Valid(world.Walkability,point))
                throw Reject("Character is outside the walkable spawn area.");
            log($"{stage}: pin {target.Pin}, character {pos}, distance {distance:F1}.");
        }
    }

    static World CurrentWorld()
    {
        var session = AccessTools.Field(player.GetType(),"Session").GetValue(player);
        return (World)AccessTools.Property(session.GetType(),"World").GetValue(session);
    }

    static void Confirmed(object __instance)
    {
        if (player == null || !worlds.Any() || (bool)AccessTools.Property(__instance.GetType(),"EditorOpen").GetValue(__instance)) return;
        var world = CurrentWorld();
        if (!worlds.TryGetValue(world,out var target)) return;
        worlds.Remove(world);
        try { Check(world,target,"Character creation confirmed"); }
        catch (InvalidOperationException e)
        {
            AccessTools.Method(player.GetType(),"Notice").Invoke(player,new object[]{e.Message,true,""});
        }
    }
}


















