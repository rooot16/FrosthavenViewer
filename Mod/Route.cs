using AStar;
using ScenarioRuleLibrary;
using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections.Generic;

public static class NpcRoute
{
    static CActor actor;
    static CClientTile last;
    static LineRenderer line,forecast;
    static ClientScenarioManager owner;

    public static void Clear()
    {
        actor = null;
        last = null;
        if (line) line.enabled = false;
    }

    public static void Tick(ClientScenarioManager board)
    {
        try
        {
            if (owner != board)
            {
                Clear();
                owner = board;
                line = null;
            }
            var key = Keyboard.current?.f8Key;
            if (key == null || !key.isPressed || !Application.isFocused)
            {
                if (actor != null) Clear();
                return;
            }
            if (key.wasPressedThisFrame)
            {
                Clear();
                if (!ScenarioScriptFrontend.GetHoveredActor(out var picked) ||
                    picked == null || picked.Type == CActor.EType.Player) return;
                actor = picked;
            }
            if (actor == null) return;
            if (actor.IsDead || actor.Tile == null) { Clear(); return; }
            ScenarioScriptFrontend.GetTileUnderCursor(out var tile);
            if (tile == last) return;
            last = tile;
            if (line) line.enabled = false;
            if (tile == null || tile.m_Tile == actor.Tile) return;
            Draw(board, tile.m_Tile.m_ArrayIndex);
        }
        catch (System.Exception e)
        {
            Clear();
            Debug.LogException(e);
        }
    }

    static void Draw(ClientScenarioManager board, Point end)
    {
        var blocked = new List<Point>();
        foreach (var other in ScenarioManager.Scenario.AllAliveActors)
        {
            if (other == actor || other.Deactivated || other.PhasedOut) continue;
            var extra = other.MultiHexArrayIndexes;
            if ((other.ArrayIndex == end || extra?.Contains(end) == true) &&
                !CAIMoveNew.CanStopOnTopOf(actor, other)) return;
            if (CActor.AreActorsEnemies(actor.Type, other.Type, actor, other, false) &&
                !CAIMoveNew.CanMoveThroughEnemy(actor, other))
            {
                blocked.Add(other.ArrayIndex);
                if (extra != null) blocked.AddRange(extra);
            }
        }
        bool fly = actor.FlyingAfterConditions;
        var start = actor.ArrayIndex;
        var context = ScenarioManager.PathFinder.FloodFill_ToLocation(actor, start, end,
            fly, false, fly || actor.IgnoreDifficultTerrain, fly || actor.IgnoreHazardousTerrain,
            0, blocked, null, null, out bool found, null, false, true, int.MaxValue,
            false, false, null, false, fly);
        var path = new List<Point>();
        if (!found || !context.GetPathTo(end, path, int.MaxValue) || path.Count == 0) return;

        DrawLine(board,start,path,ref line);
    }
    public static void ShowForecast(ClientScenarioManager board,Point start,List<Point> points){
        if(points!=null&&points.Count>0)DrawLine(board,start,new List<Point>(points),ref forecast);
    }
    public static void ClearForecast(){
        if(forecast)forecast.enabled=false;
    }
    static void DrawLine(ClientScenarioManager board, Point start,List<Point> path,ref LineRenderer line){
        if (!line)
        {
            var template = WaypointLine.s_Instance;
            if (!template) return;
            var source = template.GetComponent<LineRenderer>();
            var go = new GameObject("NPC route preview");
            go.transform.SetParent(board.transform, false);
            go.layer = template.gameObject.layer;
            line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.sharedMaterials = source.sharedMaterials;
            line.widthCurve = source.widthCurve;
            line.widthMultiplier = source.widthMultiplier;
            line.colorGradient = source.colorGradient;
            line.textureMode = source.textureMode;
            line.alignment = source.alignment;
            line.numCornerVertices = source.numCornerVertices;
            line.numCapVertices = source.numCapVertices;
            line.sortingOrder = source.sortingOrder;
        }
        if(path[0]!=start)path.Insert(0, start);
        var positions = new Vector3[path.Count];
        for (int i = 0; i < path.Count; ++i)
        {
            var cell = board.GetTile(path[i]);
            if (cell == null || !cell.m_GameObject) return;
            positions[i] = cell.m_GameObject.transform.position + Vector3.up * 0.18f;
        }
        line.positionCount = positions.Length;
        line.SetPositions(positions);
        line.enabled = true;
    }
}

internal static class Aim {
    public static List<Point> Calculate(CActor npc, CAbilityMove move, CAbilityAttack attack,
        int budget, out CActor target, out bool inReach, out List<CActor> others,out List<Point> shape)
    {
        // Process writes its result into the actor and the shared last-path cache.
        var actors = npc.AIMoveFocusActors;
        var tiles = npc.AIMoveFocusTiles;
        var path = npc.AIMoveFocusPath;
        var waypoints = npc.AIMoveFocusWaypoints;
        var ties = npc.AIMoveTieAnalysis;
        var oldPath = CActorStatic.s_LastCalculatedPathAI;
        var oldActor = CActorStatic.s_LastCalculatedPathActorAI;
        try
        {
            npc.AIMoveFocusActors = new List<CActor>();
            npc.AIMoveFocusTiles = new List<Point>();
            npc.AIMoveFocusPath = new List<Point>();
            npc.AIMoveFocusWaypoints = new List<CTile>();
            CActorStatic.s_LastCalculatedPathAI = null;
            CActorStatic.s_LastCalculatedPathActorAI = null;
            bool fly = npc.FlyingAfterConditions;
            var ai=new CAIMoveNew(npc, budget, move?.Jump == true, fly,
                fly || npc.IgnoreDifficultTerrain || move?.IgnoreDifficultTerrain == true,
                fly || npc.IgnoreHazardousTerrain || move?.IgnoreHazardousTerrain == true,
                move?.WaterTilesThatCostZero ?? 0, npc.MonsterClass.IsWaterMonster, false,
                Mathf.Max(1, attack?.Range ?? 1), budget > 0, attack, true, false);
            ai.Process();
            target = CActorStatic.s_LastCalculatedPathAI?.m_Target;
            if (target == null && npc.AIMoveFocusActors.Count > 0)
                target = npc.AIMoveFocusActors[0];
            var eval=Viewer.Get(ai,"finalFocusEval");
            var tile=Viewer.Get(eval,"bestAttackTile")??Viewer.Get(eval,"lowestCostAttackTile");
            var actor=Viewer.Get(eval,"actor") as CActor;
            if(actor!=null)target=actor;
            inReach=target!=null&&Viewer.Get(Viewer.Get(eval,"lowestCostAttackTile")??tile,"reachable") is true;
            shape=new List<Point>();
            if(inReach&&Viewer.Get(Viewer.Get(tile,"AoEPlacement"),"hexes") is IEnumerable<Point> cells)
                shape.AddRange(cells);
            others=new List<CActor>();
            if(inReach&&Viewer.Get(Viewer.Get(tile,"attackEval"),"additionalTargets") is System.Collections.IEnumerable extra)
                foreach(var item in extra)
                    if(Viewer.Get(item,"target") is CActor unit&&unit!=target&&!others.Contains(unit))others.Add(unit);
            return new List<Point>(npc.AIMoveFocusPath);
        }
        finally
        {
            npc.AIMoveFocusActors = actors;
            npc.AIMoveFocusTiles = tiles;
            npc.AIMoveFocusPath = path;
            npc.AIMoveFocusWaypoints = waypoints;
            npc.AIMoveTieAnalysis = ties;
            CActorStatic.s_LastCalculatedPathAI = oldPath;
            CActorStatic.s_LastCalculatedPathActorAI = oldActor;
        }
    }

}
