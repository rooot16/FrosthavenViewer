using System;
using System.Collections.Generic;
using System.Linq;
using ScenarioRuleLibrary;
using ScenarioRuleLibrary.YML;
using UnityEngine;
using UnityEngine.UI;
using System.Reflection;
using AStar;
using HexGroup=System.Collections.Generic.Dictionary<CClientTile,IHexControl>;
using CardData=ScenarioRuleLibrary.YML.AttackModifierYMLData;
public sealed partial class Viewer {
    // Cards of the same ID can share a YML instance. Index by position in the deck.
    readonly HashSet<int> used=new HashSet<int>();
    readonly Dictionary<CActor,int> attacks=new Dictionary<CActor,int>(),heals=new Dictionary<CActor,int>();
    readonly HashSet<Point> healingRange=new HashSet<Point>();
    List<CardData> forecastDeck;
    IEnumerator<bool> hoverCalculation;
    int deckSignature;
    void UpdateHighlight(CActor actor,List<CardData> deck){
        if(PlayerTargeting){forecastDeck=null;hoverCalculation=null;return;}
        if(!actor.IsMonsterType||deck==null)return;
        if(hoverCalculation==null&&Time.unscaledTime<deckCheck&&forecastDeck==deck)return;
        if(hoverCalculation==null||forecastDeck!=deck){
            int key=Signature(actor);
            if(forecastDeck==deck&&key==deckSignature)return;
            deckSignature=key;
            hoverCalculation=Forecast(actor,false).GetEnumerator();
        }
        try{
            if(!hoverCalculation.MoveNext())hoverCalculation=null;
        }catch(Exception ex){
            hoverCalculation=null;consumers.Clear();used.Clear();Fail(ex);
        }
        deckCheck=0;
    }
    readonly Dictionary<int,CActor> consumers=new Dictionary<int,CActor>();
    readonly Dictionary<CActor,int> deltas=new Dictionary<CActor,int>();
    readonly Dictionary<CActor,List<string>> conditions=new Dictionary<CActor,List<string>>();
    readonly HashSet<Point> rangeTiles=new HashSet<Point>(),areaTiles=new HashSet<Point>(),targets=new HashSet<Point>();
    readonly HexGroup hexes=new HexGroup();
    Dictionary<CClientTile,HexGroup> activeStars;
    // Use the game's creation and border passes without clearing the player's targeting groups.
    delegate GameObject CreateHex(WorldspaceStarHexDisplay display,CClientTile tile,IHexControl.HexType type,
        IHexControl.HexMode mode,bool hover,HexGroup group,Color? color);
    delegate void SetBorders(WorldspaceStarHexDisplay display,HexGroup group,List<CClientTile> shape);
    static T NativeHexMethod<T>(string name) where T:Delegate{
        var method=typeof(WorldspaceStarHexDisplay).GetMethod(name,
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
        return method==null?null:Delegate.CreateDelegate(typeof(T),method,false) as T;
    }
    static readonly CreateHex createHex=NativeHexMethod<CreateHex>("CreateStar");
    static readonly SetBorders setBorders=NativeHexMethod<SetBorders>("SetHexBorders");
    readonly List<WorldspacePanelUIController> blinking=new List<WorldspacePanelUIController>();
    readonly List<Tuple<WorldspacePanelUIController,string>> icons=new List<Tuple<WorldspacePanelUIController,string>>();
    bool redrawWorld;
    int signature;
    int Signature(CActor owner){
        int key=Choosing?-round:round;
        unchecked{
            foreach(var a in actors){
                key=key*31+a.Health+a.ArrayIndex.GetHashCode()+Speed(a);
                key=key*31+(a.PlayedThisRound?1:0)+(a.TurnStarted?2:0)+(a.IsMonsterType?Current(a)?.ID??0:0);
            }
            var d=DeckOf(owner);
            if(d!=null)foreach(var c in d)key=key*31+c.GetHashCode();
        }
        return key;
    }
    void ClearPrediction(){
        EndWorld();focus=null;path=null;hoverCalculation=null;forecastDeck=null;attacks.Clear();heals.Clear();healingRange.Clear();
        conditions.Clear();deltas.Clear();redrawWorld=true;deckCheck=0;signature=0;
    }
    static IEnumerable<CMonsterAbilityCard> Turns(object state,CActor a){
        var script=ListOf(state,"ScenarioScripts").FirstOrDefault(x=>Get(x,"_boss")==a);
        if(script!=null){
            var b=Get(script,"_bossCard") as CMonsterAbilityCard;
            var m=Get(script,"_monsterCard") as CMonsterAbilityCard;
            if(b!=null&&m!=null&&(Yes(script,"_bossIsFirst")||Yes(script,"_monsterIsFirst"))){
                yield return b;yield return m;yield break;
            }
        }
        yield return Current(a);
    }
    IEnumerable<bool> Forecast(CActor selectedActor,bool world){
        var deck=DeckOf(selectedActor);
        forecastDeck=deck;used.Clear();consumers.Clear();
        int offset=0;
        bool uncertain=deck==null;
        var queue=actors.Where(a=>a.IsMonsterType&&!Spent(a)&&(Choosing||!a.TurnStarted)&&Revealed(a)&&DeckOf(a)==deck)
            .SelectMany(a=>Turns(live,a).Select(c=>new {actor=a,card=c,initiative=Convert.ToInt32(c?.GetMonsterCardYML?.Initiative??999)}))
            .OrderBy(x=>x.initiative).ThenBy(x=>Speed(x.actor)).ToList();
        foreach(var turn in queue){
            var a=turn.actor;bool mine=world&&a==selectedActor;
            if(!world)yield return true;
            var card=turn.card;
            if(card?.Action?.Abilities==null){uncertain=true;continue;}
            if(a.Tokens.HasKey(CCondition.ENegativeCondition.Stun,false)){
                continue;
            }
            CAbilityMove move=null;
            bool attacked=false;
            var pos=a.ArrayIndex;
            foreach(var raw in card.Action.Abilities){
                if(raw==null)continue;
                var ability=CEnemyActor.CloneAbilityAndApplyBaseStats(a,raw,a.MonsterClass,false);
                if(ability==null)continue;
                string kind=ability.AbilityType.ToString();
                if(ability is CAbilityMove movement){move=movement;continue;}
                if(ability is CAbilityAttack attack){
                    if(attack.StoppedByDisarm(a))continue;
                    if(attacked&&pos!=a.ArrayIndex){uncertain=true;continue;}
                    attacked=true;
                    int budget=move==null||a.Tokens.HasKey(CCondition.ENegativeCondition.Immobilize,false)?0:Math.Max(0,move.Strength);
                    var route=Aim.Calculate(a,move,attack,budget,out var target,out bool reach,out var others,out var area);
                    move=null;
                    if(budget>0&&route.Count>0)pos=route.Last();
                    if(mine){
                        if(budget>0)path=route;
                        focus=target;
                        foreach(var t in GameState.GetTilesInRange(pos,Math.Max(1,attack.Range)))
                            if(t!=null&&t.IsWalkable&&(t.m_HexMap?.RevealedAndNotDestroyed==true||t.m_Hex2Map?.RevealedAndNotDestroyed==true))
                                rangeTiles.Add(t.m_ArrayIndex);
                        areaTiles.UnionWith(area);
                        if(reach&&target!=null){
                            targets.Add(target.ArrayIndex);
                            foreach(var other in others)targets.Add(other.ArrayIndex);
                        }
                    }
                    if(!reach||target==null)continue;
                    int nth=0;
                    foreach(var victim in new[]{target}.Concat(others).Distinct()){
                        if(mine)attacks[victim]=attack.Strength;
                        int power=attack.Strength+(victim.Tokens.HasKey(CCondition.ENegativeCondition.Poison,false)?1:0);
                        var stats=Get(a.MonsterClass,"m_CurrentMonsterStat");
                        int pierce=Math.Max(attack.Pierce,N(stats,"Pierce"));
                        if(!uncertain){
                            bool adjacent=!attack.IsMeleeAttack&&CActor.GetDistanceTo(pos,victim.ArrayIndex,false)==1;
                            var summary=Get(victim,"AttackSummary");
                            bool activeSummary=Get(summary,"Actor")==victim&&Yes(summary,"IsTargeted");
                            bool adv=Yes(stats,"Advantage")||activeSummary&&Yes(summary,"AttackersGainAdvantage");
                            bool dis=activeSummary&&Yes(summary,"AttackersGainDisadvantage")||adjacent||
                                Yes(Get(victim.Class,"m_CurrentMonsterStat"),"AttackersGainDisadvantage");
                            var mode=a.GetAdvantageStatus(adv,dis,nth++);
                            var first=offset;
                            while(offset<deck.Count&&deck[offset].Rolling)offset++;
                            int terminal=offset++;
                            bool compare=mode.ToString()!="None";
                            if(compare)offset++;
                            if(offset>deck.Count)uncertain=true;
                            else{
                                int chosen=terminal;
                                if(compare&&CActor.ChooseCardBasedOnAdvantage(power,deck[terminal],deck[terminal+1],mode,a)==deck[terminal+1])chosen++;
                                int factor=1;
                                for(int i=first;i<offset;i++){
                                    consumers[i]=a;
                                    if(i!=chosen&&(i>=terminal||mode.ToString()=="Disadvantage"))continue;
                                    var c=deck[i];used.Add(i);
                                    string math=c.MathModifier;
                                    if(int.TryParse(math,out var add))power+=add;
                                    else if(!string.IsNullOrEmpty(math)&&"xX*×".Contains(math[0])&&int.TryParse(math.Substring(1),out var times))factor*=times;
                                    else uncertain=true;
                                    foreach(string token in c.Name.Split('_')){
                                        if(token.StartsWith("Pierce")&&int.TryParse(token.Substring(6),out var bonus))pierce+=bonus;
                                        if(mine&&ActionName(token)!=token&&token!="Attack")Effect(victim,token);
                                    }
                                }
                                power*=factor;
                            }
                        }
                        if(!mine)continue;
                        if(Get(attack,"m_NegativeConditions") is System.Collections.IDictionary debuffs)
                            foreach(var debuff in debuffs.Keys)Effect(victim,debuff.ToString());
                        foreach(var effect in ListOf(attack,"AttackEffects"))
                            foreach(var debuff in ListOf(effect,"NegativeConditions"))Effect(victim,debuff.ToString());
                        if(uncertain)continue;
                        int damage=Yes(victim,"IsImmuneToDamage")?0:Math.Max(0,power-Math.Max(0,victim.CachedShieldValue-pierce));
                        bool ward=victim.Tokens.HasKey(CCondition.EPositiveCondition.Ward);
                        bool brittle=victim.Tokens.HasKey(CCondition.ENegativeCondition.Brittle,false);
                        if(ward!=brittle)damage=ward?damage/2:damage*2;
                        Delta(victim,-damage);

                    }
                }else if(mine){
                    int range=Math.Max(0,ability.Range);
                    if(kind=="Heal"){
                        if(range>0)foreach(var t in GameState.GetTilesInRange(pos,range))
                            if(t!=null&&t.IsWalkable&&(t.m_HexMap?.RevealedAndNotDestroyed==true||t.m_Hex2Map?.RevealedAndNotDestroyed==true))
                                healingRange.Add(t.m_ArrayIndex);
                        var patient=actors.Where(b=>Revealed(b)&&b.Health<b.MaxHealth&&!CActor.AreActorsEnemies(a.Type,b.Type,a,b,false)&&
                            (b==a||range>0&&CActor.GetDistanceTo(pos,b.ArrayIndex,false)<=range))
                            .OrderByDescending(b=>b.MaxHealth-b.Health).FirstOrDefault();
                        if(patient!=null){
                            heals[patient]=ability.Strength;
                            if(patient.Tokens.HasKey(CCondition.ENegativeCondition.Poison,false))Effect(patient,"RemovePoison");
                            else if(!Yes(patient,"CachedHealingBlocked"))Delta(patient,ability.Strength);
                        }
                    }else if(kind=="Shield"||kind=="Retaliate"||kind=="Strengthen"||kind=="Invisible")Effect(a,kind);
                }
            }
            if(mine&&move!=null&&!attacked&&!a.Tokens.HasKey(CCondition.ENegativeCondition.Immobilize,false)){
                path=Aim.Calculate(a,move,null,Math.Max(0,move.Strength),out focus,out _,out _,out _);
            }
        }
    }
    void Delta(CActor a,int value){
        deltas.TryGetValue(a,out int old);
        deltas[a]=Math.Max(-a.Health,Math.Min(Math.Max(0,a.MaxHealth-a.Health),old+value));
    }
    void Effect(CActor a,string key){
        if(!conditions.TryGetValue(a,out var keys))conditions[a]=keys=new List<string>();
        if(!keys.Contains(key))keys.Add(key);
    }
    void EndWorld(){
        NpcRoute.ClearForecast();
        foreach(var pair in hexes){
            if(!activeStars.TryGetValue(pair.Key,out var owner)||owner!=hexes)continue;
            activeStars.Remove(pair.Key);
            var go=pair.Value.GameObject;
            if(go)ObjectPool.Recycle(go,GlobalSettings.Instance.m_GenericHexStar,null);
        }
        activeStars=null;
        hexes.Clear();targets.Clear();areaTiles.Clear();rangeTiles.Clear();
        foreach(var bar in blinking)if(bar)try{
            bar.UnhighlightSelected();bar.ResetDamagePreview(0);
            bar.Focus(false,"FHViewer");
            SetOutline(bar,false);
        }catch(Exception e){Fail(e);}
        blinking.Clear();
        foreach(var pair in icons)if(pair.Item1)try{pair.Item1.RemoveEffect(pair.Item2);}catch(Exception e){Fail(e);}
        icons.Clear();
    }
    static void SetOutline(WorldspacePanelUIController ui,bool enabled){
        var outline=Get(ui,"Outlinable") as EPOOutline.Outlinable;
        if(!outline||WorldspaceUITools.Instance==null)return;
        if(enabled)WorldspaceUITools.Instance.EnableAbilityFocusOutline(outline);
        else WorldspaceUITools.Instance.DisableAbilityFocusOutline(outline);
    }
    void DrawWorld(){
        if(selected==null||!redrawWorld||PlayerTargeting)return;
        redrawWorld=false;
        NpcRoute.ShowForecast(board,selected.ArrayIndex,path);
        foreach(var actor in attacks.Keys.Union(heals.Keys)){
            if(!panels.TryGetValue(actor,out var ui)||!ui)continue;
            blinking.Add(ui);
            bool heal=heals.ContainsKey(actor)&&!attacks.ContainsKey(actor);
            ui.Focus(true,"FHViewer");
            ui.HighlightPreview(heal);
            ui.HighlightSelected();
            SetOutline(ui,true);
            if(heal){
                ui.PreviewHeal(heals[actor]);
            }else if(deltas.TryGetValue(actor,out int change)){
                int damage=Math.Max(0,-change);
                ui.HealthBar.UpdateColors(damage,attacks[actor]);
                ui.HealthBar.PreviewAttack(actor.Health,damage,attacks[actor],actor.OriginalMaxHealth,true);
                if(Get(ui,"m_InfoBar") is WorldspaceUI.InfoBar info)
                    info.PreviewAttack(actor.Health,damage,attacks[actor],true,false,false,false);
            }
        }
        foreach(var pair in conditions){
            if(!panels.TryGetValue(pair.Key,out var ui)||!ui)continue;
            foreach(var key in pair.Value){
                var sprite=Asset(key=="Strengthen"?"strenghten":key.ToLowerInvariant());
                if(!sprite)continue;
                var id="fhviewer.preview."+key;
                ui.AddEffect(id,sprite,"预计 "+ActionName(key),"",true);
                icons.Add(Tuple.Create(ui,id));
            }
        }
        var display=WorldspaceStarHexDisplay.Instance;
        if(!display)return;
        activeStars=Get(display,"m_CurrentlyActiveStars") as Dictionary<CClientTile,HexGroup>;
        if(activeStars==null||createHex==null||setBorders==null){
            Fail(new MissingMethodException("WorldspaceStarHexDisplay: missing native range display API"));
            return;
        }
        var patients=new HashSet<Point>(heals.Keys.Select(x=>x.ArrayIndex));
        var shape=new List<CClientTile>();
        foreach(var point in rangeTiles.Union(areaTiles).Union(targets).Union(healingRange).Union(patients)){
            var tile=board.GetTile(point);
            if(tile==null||!tile.m_GameObject||activeStars.ContainsKey(tile))continue;
            bool positive=patients.Contains(point)||healingRange.Contains(point)&&!rangeTiles.Contains(point);
            var type=positive?IHexControl.HexType.PositiveEffect:IHexControl.HexType.NegativeEffect;
            var mode=patients.Contains(point)||targets.Contains(point)?IHexControl.HexMode.Selected:
                areaTiles.Contains(point)?IHexControl.HexMode.SelectedAOEWithoutTarget:IHexControl.HexMode.Reach;
            if(createHex(display,tile,type,mode,false,hexes,null)&&mode!=IHexControl.HexMode.Reach)
                shape.Add(tile);
        }
        if(hexes.Count>0)setBorders(display,hexes,shape.Count==0?null:shape);
    }
}
