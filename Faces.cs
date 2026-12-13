// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Saving;

namespace CustomStartBuilder;
internal static partial class Spawn
{
    // The world snapshot is still the template until EndCreation. Build the
    // portrait from the same SavedKit and preview source as EditorPreviews.
    sealed record Face(CharacterId Id,CharacterDraft Draft,int Version,Pack Head,long Key,CharacterAppearance Look, Vector3 Position);
    static long nextFaceKey=1L<<51;
    static Dictionary<CharacterId,CharacterDraft> CurrentDrafts() =>
        (Dictionary<CharacterId,CharacterDraft>)AccessTools.Property(waiting.Session.GetType(),"Drafts").GetValue(waiting.Session);

    // At most 14 rows at the current panel height. Reserve one small ring
    // of cells only while the editor owns the stage. Neighbours keep their
    // cells when scrolling, even across a wrap. The HUD is never patched.
    const int FaceSlots=16;
    static void RequestFaces(object __instance)
    {
        if(waiting==null || !Active()) return;
        var renderer=__instance.GetType();
        var requests=(List<PortraitRequest>)AccessTools.Property(renderer,"PortraitRequests").GetValue(__instance);
        requests.Clear();
        waiting.Shown=(IDictionary)AccessTools.Field(renderer,"_portraitShown").GetValue(__instance);
        var g=waiting.Gear;
        int first=g.FirstRow,end=Math.Min(waiting.Names.Length,first+g.RowCount);
        var drafts=CurrentDrafts();
        var previews=AccessTools.Property(waiting.Panel.GetType(),"Previews").GetValue(waiting.Panel);
        var draws=(CharacterDrawList)AccessTools.Property(renderer,"Draws").GetValue(__instance);
        var cache=waiting.Faces;
        for(int row=first;row<end;row++)
        {
            int cell=row%FaceSlots;
            var id=g.Id(row);
            drafts.TryGetValue(id,out var draft);
            int version=draft?.Version??0;
            var face=cache[cell];
            // A Clear is a queued Pack with no item, distinct from an untouched slot.
            var head=g.HeadChange(id);
            if(face==null || face.Id!=id || face.Draft!=draft || face.Version!=version || face.Head!=head)
            {
                cache[cell]=null;
                var snapshot=waiting.World.Snapshot.Characters.FirstOrDefault(c=>c.Id==id);
                var look=snapshot?.Appearance;
                if(look?.Loadout==null) continue;
                if(version!=0 || head!=null)
                {
                    var source=(Func<string,Loadout,bool,CharacterAppearance>)AccessTools.Property(previews.GetType(),"PreviewSource").GetValue(previews);
                    var kit=QueuedOutfit(g,id,look.Loadout);
                    if(draft!=null) kit=SavedKit.Wear(kit,draft.Record,g.Database);
                    look=source?.Invoke(look.Character?.StringId,kit,look.Shaved);
                    if(look==null || look.Race!=(draft?.Race??snapshot.Appearance.Race)) continue;
                }
                var fetch=(Action<CharacterAppearance>)AccessTools.Property(previews.GetType(),"PreviewFetch").GetValue(previews);
                fetch?.Invoke(look);
                var warm=(Action<CharacterAppearance,bool>)AccessTools.Property(previews.GetType(),"PreviewWarm").GetValue(previews);
                warm?.Invoke(look,true);
                cache[cell]=face=new(id,draft,version,head,++nextFaceKey,look,snapshot.Position);
            }
            requests.Add(new PortraitRequest(face.Key,cell,(uint)face.Version));
            draws.Add(new CharacterInstance(face.Key,face.Look,face.Position,0,Array.Empty<CharacterPose>()){Hidden=true});
        }
    }

    // The editor calls Update and DrawStage directly. Unlike WorldFrame it
    // skips DrawPortraits, leaving even a correct new request unpublished.
    static void PaintFaces(object __instance)
    {
        if(waiting==null || !Active() || waiting.Gear.RowCount==0) return;
        AccessTools.Method(__instance.GetType(),"DrawPortraits").Invoke(__instance,null);
        // WorldFrame normally services UiPainter material-keyed requests.
        AccessTools.Method(__instance.GetType(),"DrawIcons").Invoke(__instance,null);
    }

    static bool FaceReady(CharacterId id,int cell)
    {
        CurrentDrafts().TryGetValue(id,out var draft);
        var face=waiting.Faces[cell];
        if(face==null || face.Id!=id || face.Draft!=draft || face.Version!=(draft?.Version??0)
            || face.Head!=waiting.Gear.HeadChange(id)) return false;
        var shown=waiting.Shown?[cell];
        return shown!=null && (long)AccessTools.Property(shown.GetType(),"Key").GetValue(shown)==face.Key;
    }
}

