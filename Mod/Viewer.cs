using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using UnityEngine;
using UnityEngine.InputSystem;
using ScenarioRuleLibrary;
using AStar;

[BepInPlugin("rooot16.fhviewer", "FHViewer", "0.4.5")]
[BepInProcess("Frosthaven.exe")]
public sealed class FHViewerPlugin : BaseUnityPlugin {
    void Awake(){
        Viewer.Log=Logger;
        UnityEngine.SceneManagement.SceneManager.sceneLoaded+=SceneLoaded;
        EnsureHost();
        Logger.LogInfo("FHViewer 0.4.5 initialized");
    }
    static Viewer host;
    static void SceneLoaded(UnityEngine.SceneManagement.Scene scene,UnityEngine.SceneManagement.LoadSceneMode mode){
        EnsureHost();
    }
    static void EnsureHost(){
        if(!host){
            var root=new GameObject("FHViewer HUD");
            DontDestroyOnLoad(root);
            host=root.AddComponent<Viewer>();
        }
        if(!host.gameObject.activeSelf)host.gameObject.SetActive(true);
        host.enabled=true;
    }
}

[DefaultExecutionOrder(-400)]
public sealed partial class Viewer : MonoBehaviour {
    internal static BepInEx.Logging.ManualLogSource Log;
    internal static object Get(object o,string name){
        if(o==null)return null;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
        for(Type t=o.GetType();t!=null;t=t.BaseType){
            var f=t.GetField(name,flags)??t.GetField("<"+name+">k__BackingField",flags);
            if(f!=null)return f.GetValue(o);
        }
        return null;
    }
    static IEnumerable<object> ListOf(object o,string key){
        return (Get(o,key) as IEnumerable)?.Cast<object>()??Enumerable.Empty<object>();
    }
    static string S(object o,string n)=>Get(o,n)?.ToString()??"";
    static int N(object o,string n)=>Convert.ToInt32(Get(o,n)??0);
    static bool Yes(object o,string n)=>Get(o,n) is true;
    static string Id(CActor a)=>a?.ActorGuid??"";
    volatile Art art;
    string Name(CActor a){
        string name=a?.Class?.ID??a?.Type.ToString()??"未知";
        if(name.Contains("PropDummy")&&mission==115)return "能量塔";
        return art?.UnitTitle(name)??name;
    }
    string Title(string key)=>art?.Title(key??"")??key;
    bool visible=true,collapsed,ready;
    ClientScenarioManager board;
    object battle,live;
    readonly List<CActor> actors=new List<CActor>();
    CActor selected,focus;
    int round,mission;
    float next;
    string error;
    Font font;
    Rect chart;
    List<Point> path;
    static bool PlayerTargeting {
        get {
            var action=PhaseManager.CurrentPhaseAction;
            return action!=null&&(action.CurrentPhaseAbility?.TargetingActor??action.ActorInitiator)?.Type==CActor.EType.Player;
        }
    }

    void Awake(){
        font=Font.CreateDynamicFontFromOSFont(new[]{"Microsoft YaHei","SimHei","Arial"},16);
        if(!font)font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        chart=new Rect(16,16,392,350);
        string dir=Path.Combine(Paths.CachePath,"FHViewer");
        System.Threading.Tasks.Task.Run(()=>{
            try{
                Directory.CreateDirectory(dir);
                art=new Art(Paths.GameRootPath,dir);
            }catch(Exception ex){Log.LogWarning(ex.Message);}
        });
    }
    void Fail(Exception e){
        if(error!=e.Message){error=e.Message;Log.LogWarning(e);}
    }
    bool Revealed(CActor a)=>a.Tile!=null&&(a.Tile.m_HexMap?.RevealedAndNotDestroyed==true||a.Tile.m_Hex2Map?.RevealedAndNotDestroyed==true);
    void Update(){
        try{
            var k=Keyboard.current;
            if(k!=null&&k.f10Key.wasPressedThisFrame){
                visible=!visible;NpcRoute.Clear();Select(null);
                if(!visible){BlockZoom(false);ReleaseDrag();}
            }
            if(hud)hud.gameObject.SetActive(visible);
            if(Time.unscaledTime>=next){
                next=Time.unscaledTime+1;
                bool prev=ready;
                Refresh();
                if(prev!=ready){Log.LogInfo("Battle ready="+ready);invalidate=true;}
            }
            if(!visible)return;
            if(!hud)InitUI();
            if(ready&&selected!=null&&(PlayerTargeting||MenuOpen))Select(null);
            MeterUpdate();
            if(!ready||!board||dragging||overMeter||MenuOpen){NpcRoute.Clear();return;}
            NpcRoute.Tick(board);
            if(k!=null&&k.escapeKey.wasPressedThisFrame)Select(null);
            if(k!=null&&k.f9Key.wasPressedThisFrame){
                var a=HoveredUnit();
                Select(a==selected?null:a);
            }
        }catch(Exception e){Fail(e);}
    }
    void LateUpdate(){
        if(!visible||!hud)return;
        try{UpdateCards();}catch(Exception ex){Fail(ex);}
    }
    void OnApplicationFocus(bool value){if(!value){BlockZoom(false);ReleaseDrag();}}
    void OnDisable(){BlockZoom(false);ReleaseDrag();NpcRoute.Clear();EndWorld();}
    void OnDestroy(){FreeArt();}
    void Refresh(){
        if(!board)board=FindObjectOfType<ClientScenarioManager>();
        if(!board){if(ready)EndWorld();ready=false;selected=focus=null;path=null;expandFocus=null;return;}
        var game=ScenarioManager.Scenario;
        var state=ScenarioManager.CurrentScenarioState;
        ready=board&&state!=null&&game?.AllAliveActors!=null;
        if(!ready){if(selected!=null)EndWorld();selected=focus=null;path=null;expandFocus=null;NpcRoute.Clear();return;}
        if(battle!=game){
            invalidate=true;offset=0;ResetAnchors();ClearPrediction();battle=game;selected=focus=null;path=null;logs.Clear();names.Clear();teams.Clear();heroes.Clear();dead.Clear();expanded=detail=null;lastStats=null;
            var m=Regex.Match(string.Join(" ",ListOf(state,"ScenarioScripts").Select(x=>x.GetType().Name))+" "+state.ID+" "+state.Name,@"(?i)(?:FH_?(?:Scenario_Campaign_)?|FS_)(\d{1,3})(?!\d)");
            int.TryParse(m.Groups[1].Value,out mission);
        }
        if(live!=null&&round!=state.RoundNumber)ClearPrediction();
        if(round!=state.RoundNumber)invalidate=true;live=state;round=state.RoundNumber;
        actors.Clear();
        foreach(var a in game.AllAliveActors){
            if(a==null||a.PhasedOut||a.Deactivated||a.Tile==null)continue;
            Remember(a);
            if(Revealed(a)){
                if(!knownUnits.Contains(a))knownActors=-1;
                actors.Add(a);
            }
        }
        actors.Sort((a,b)=>Speed(a).CompareTo(Speed(b)));
        try{ReadStats(game,state);}catch(Exception e){Fail(e);}

        if(selected!=null&&!actors.Contains(selected))Select(null);
        if(selected!=null&&signature!=Signature(selected))Select(selected);
    }
    static bool Choosing=>PhaseManager.IsInCardsSelectionPhase;
    static bool Spent(CActor a)=>!Choosing&&a.PlayedThisRound&&!a.TurnStarted;
    CActor expandFocus;
    void Select(CActor a){
        if(a!=null&&(PlayerTargeting||MenuOpen))a=null;
        selected=a;ClearPrediction();invalidate=true;signature=a!=null?Signature(a):0;
        if(a==null||!a.IsMonsterType||Spent(a)||(!Choosing&&a.TurnStarted)||!Revealed(a))return;
        try{deckSignature=signature;foreach(var step in Forecast(a,true)){} }catch(Exception ex){Fail(ex);}
    }
}
