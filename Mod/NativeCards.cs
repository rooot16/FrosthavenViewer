using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using ScenarioRuleLibrary;
using ScenarioRuleLibrary.YML;
using TMPro;
using AStar;

public sealed partial class Viewer {
    ActorStatPanel panel;
    FHGUI.Scenario.FHScenarioViewController controller;
    UIHoverInfoHints hints;
    MonsterUIDataSO library;
    UIScenarioAttackModifier modifier;
    CActor deckActor;
    sealed class CardPanel {
        public RectTransform root;
        public CMonsterAbilityCard current,next;
        public bool below,spent,choosing;
        public float width;
        public readonly List<CAbilityCard> hand=new List<CAbilityCard>();
    }
    readonly Dictionary<CActor,CardPanel> faces=new Dictionary<CActor,CardPanel>();
    CardPanel activeFace;
    RectTransform hpAnchor,inspectAnchor;
    readonly Vector3[] corners=new Vector3[4];
    readonly HashSet<CActor> knownUnits=new HashSet<CActor>();
    int knownActors=-1;
    readonly Dictionary<CActor,WorldspacePanelUIController> panels=new Dictionary<CActor,WorldspacePanelUIController>();
    bool reported;
    readonly Dictionary<List<AttackModifierYMLData>,DeckPanel> deckPanels=new Dictionary<List<AttackModifierYMLData>,DeckPanel>();
    sealed class DeckPanel {
        public RectTransform root;
        public readonly List<Image> borders=new List<Image>();
        public readonly List<AttackModifierYMLData> cards=new List<AttackModifierYMLData>();
        public Text rest;
        public float step;
    }
    DeckPanel activeDeck;
    static bool MenuOpen {
        get {
            var window=UIWindow.FocusedWindow;
            return !Application.isFocused||TimeManager.IsPaused||(window&&window.IsOpen&&window.IsPopUp);
        }
    }
    CActor HoveredUnit(){
        if(MenuOpen||!panel||!panel.isActiveAndEnabled||UIManager.IsPointerOverUI)return null;
        var window=Get(panel,"window") as UIWindow;
        if(window&&(!window.IsVisible||!window.IsOpen))return null;
        return panel.ActorShown;
    }
    void ResetAnchors(){
        panel=null;hints=null;modifier=null;library=null;deckActor=null;
        faces.Clear();activeFace=null;if(hoverRoot)Empty(hoverRoot);
        hpAnchor=inspectAnchor=null;reported=false;knownActors=-1;panels.Clear();
        portraits.Clear();portraitKeys.Clear();deckPanels.Clear();activeDeck=null;if(deckRoot)Empty(deckRoot);
    }
    static T SceneObject<T>() where T:Component=>Resources.FindObjectsOfTypeAll<T>()
        .FirstOrDefault(x=>x&&x.gameObject.scene.isLoaded);
    void Discover(){
        if(actors.Count==0||knownActors==actors.Count)return;
        knownActors=actors.Count;
        knownUnits.Clear();knownUnits.UnionWith(actors);
        foreach(var a in faces.Keys.Where(a=>!knownUnits.Contains(a)).ToList()){
            var view=faces[a];
            if(view.root)Destroy(view.root.gameObject);
            if(view==activeFace)activeFace=null;
            faces.Remove(a);
        }
        if(!controller)controller=SceneObject<FHGUI.Scenario.FHScenarioViewController>();
        if(!panel)panel=Get(controller,"m_ActorStatPanel") as ActorStatPanel??SceneObject<ActorStatPanel>();
        if(!hints)hints=Get(controller,"m_HoverHints") as UIHoverInfoHints??SceneObject<UIHoverInfoHints>();
        if(!library){
            library=Resources.FindObjectsOfTypeAll<MonsterUIDataSO>().FirstOrDefault(x=>x&&Get(x,"BasePrefab")!=null);

        }
        if(!modifier)modifier=Get(panel,"modifierPrefab") as UIScenarioAttackModifier;
        if(!modifier)modifier=Get(SceneObject<ModifiersDisplayController>(),"modifierPrefab") as UIScenarioAttackModifier;
        foreach(var av in FindObjectsOfType<InitiativeTrackActorAvatarBase>()){
            if(Get(av,"_actor") is CActor unit&&Get(av,"m_AvatarImage") is Image img&&img.sprite)
                portraits[Id(unit)]=img.sprite;
        }
        foreach(var actor in FindObjectsOfType<ActorBehaviour>()){
            if(!(Get(actor,"m_Actor") is CActor a))continue;
            var ui=Get(actor,"m_WorldspacePanelUI") as WorldspacePanelUIController;
            if(!ui)continue;
            panels[a]=ui;
        }
        if(!reported&&actors.Count>0){
            reported=true;
            Log.LogInfo("HUD anchors: stats="+(bool)panel+", hints="+(bool)hints+", monster="+(bool)library+", modifier="+(bool)modifier+", health="+panels.Count);
        }
    }
    static RectTransform ActiveRect(object target){
        var go=target is Component c&&c?c.gameObject:target as GameObject;
        return go&&go.activeInHierarchy?go.transform as RectTransform:null;
    }
    Rect BoundsOf(RectTransform rt){
        if(!rt)return default;
        var canvas=rt.GetComponentInParent<Canvas>();
        var cam=canvas&&canvas.renderMode!=RenderMode.ScreenSpaceOverlay?canvas.worldCamera:null;
        rt.GetWorldCorners(corners);
        var lo=RectTransformUtility.WorldToScreenPoint(cam,corners[0]);
        var hi=RectTransformUtility.WorldToScreenPoint(cam,corners[2]);
        return Rect.MinMaxRect(lo.x,lo.y,hi.x,hi.y);
    }
    static void Passive(RectTransform box){
        foreach(var graphic in box.GetComponentsInChildren<Graphic>(true))graphic.raycastTarget=false;
        var canvas=box.GetComponent<CanvasGroup>()??box.gameObject.AddComponent<CanvasGroup>();
        canvas.blocksRaycasts=false;canvas.interactable=false;canvas.alpha=1;
    }
    static void Fit(RectTransform t,float x,float y,float width,float height){
        var size=t.rect.size;
        if(size.x<=0||size.y<=0)size=new Vector2(width,height);
        t.anchorMin=t.anchorMax=t.pivot=Vector2.zero;t.sizeDelta=size;
        float scale=Mathf.Min(width/size.x,height/size.y);
        t.localScale=Vector3.one*scale;
        t.anchoredPosition=new Vector2(x+(width-size.x*scale)/2,y+(height-size.y*scale)/2);
        t.localRotation=Quaternion.identity;
    }
    void MonsterFace(Transform root,CActor a,CMonsterAbilityCard card,float x,float y,float w,float h,string heading){
        Label(root,heading,x,y+h,w,23,14,TextAnchor.MiddleCenter,gold);
        if(library){
            MonsterRoundCardUI clone=null;
            try{
                var template=library.GetMonsterCardPrefab(card.ID)??Get(library,"BasePrefab") as MonsterRoundCardUI;
                if(template){
                    clone=Instantiate(template,root,false);
                    clone.gameObject.SetActive(true);
                    if(a is CEnemyActor e)clone.Init(card.GetMonsterCardYML,e,false,null);
                    else clone.Init(card.GetMonsterCardYML,a.MonsterClass,false,null);
                    var box=(RectTransform)clone.transform;
                    Fit(box,x,y,w,h);Passive(box);return;
                }
            }catch(Exception ex){if(clone)Destroy(clone.gameObject);Fail(ex);}
        }
        Image(root,x,y,w,h,ink);
        Image(root,x,y,w,h,Color.white,Asset("face")).color=new Color(1,1,1,.7f);
        Image(root,x,y,w,h,Color.white,Asset(a.IsElite?"gold":"border")).color=new Color(1,1,1,.7f);
        var info=card.GetMonsterCardYML;
        Label(root,info?.Initiative+"  "+Title(info?.Name),x+9,y+h-41,w-18,38,15,TextAnchor.MiddleCenter,gold);
        int i=0;
        if(card.Action?.Abilities!=null)foreach(var raw in card.Action.Abilities){
            if(raw==null)continue;
            var effect=CEnemyActor.CloneAbilityAndApplyBaseStats(a,raw,a.MonsterClass,false);
            if(effect==null)continue;
            float row=y+h-66-i++*22;
            var name=effect.AbilityType.ToString();
            Icon(root,name.ToLowerInvariant(),x+12,row,21,"·");
            Label(root,ActionName(name)+" "+effect.Strength+(effect.Range>1?"  范围 "+effect.Range:""),x+37,row,w-42,21,14);
        }
    }
    static List<AttackModifierYMLData> DeckOf(CActor a){
        if(a?.Class is CCharacterClass character)return character.AttackModifierCards;
        if(a==null||!a.IsMonsterType)return null;
        var deck=a.Type==CActor.EType.Enemy2?MonsterClassManager.Enemy2MonsterAttackModifierDeck:
            a.IsEnemyMonsterType?MonsterClassManager.EnemyMonsterAttackModifierDeck:MonsterClassManager.AlliedMonsterAttackModifierDeck;
        return deck?.AttackModifierCards;
    }
    void ModifierFace(Transform root,AttackModifierYMLData c,float x,float y,float size){
        Image(root,x,y,size,size,new Color(.09f,.095f,.11f));
        if(modifier){
            UIScenarioAttackModifier clone=null;
            try{
                clone=Instantiate(modifier,root,false);
                clone.gameObject.SetActive(true);clone.Init(c,1,true);
                var rt=(RectTransform)clone.transform;
                Fit(rt,x,y,size,size);Passive(rt);return;
            }catch(Exception e){if(clone)Destroy(clone.gameObject);Fail(e);}
        }
        Label(root,ModNames.TryGetValue(c.Name,out var t)?t:c.MathModifier,x+3,y+3,size-6,size-6,16,TextAnchor.MiddleCenter);
    }
    static void Pin(RectTransform root,float x,float y,float width,float height){
        Place(root,Mathf.Clamp(x,6,Mathf.Max(6,Screen.width-width-6)),Mathf.Clamp(y,6,Mathf.Max(6,Screen.height-height-6)),width,height);
    }
    void UpdateCards(){
        if(ready&&board&&!dragging&&expandFocus!=null){
            var unit=expandFocus;expandFocus=null;
            var cell=board.GetTile(unit.ArrayIndex);
            var cam=FindObjectOfType<CameraController>();
            if(cell!=null&&cell.m_GameObject&&cam)cam.SmartFocus(cell.m_GameObject,true);
        }
        if(!ready||!board||dragging||overMeter||MenuOpen){
            hoverRoot.gameObject.SetActive(false);deckRoot.gameObject.SetActive(false);
            return;
        }
        Discover();
        var hover=HoveredUnit();
        if(selected!=null&&PlayerTargeting)Select(null);
        if(hover!=null&&(hover.IsDead||!Revealed(hover)))hover=null;
        if(Mouse.current!=null&&Mouse.current.leftButton.wasPressedThisFrame&&!PlayerTargeting&&!UIManager.IsPointerOverUI){
            var target=hover!=null&&hover.IsMonsterType?hover:null;
            if(target!=selected)Select(target);
        }
        var actor=hover;
        if(actor!=null&&actor.Type!=CActor.EType.Player&&!actor.IsMonsterType)actor=null;

        DrawWorld();
        if(actor==null){
            hoverRoot.gameObject.SetActive(false);deckRoot.gameObject.SetActive(false);return;
        }
        hpAnchor=ActiveRect(Get(panel,actor.Type==CActor.EType.Player?"characterHpBar":"enemyHpBar"));
        inspectAnchor=ActiveRect(Get(hints,"m_ContainerInfo"));
        var rect=BoundsOf(hpAnchor);
        var inspect=BoundsOf(inspectAnchor);
        if(!hpAnchor||!inspectAnchor||rect.width<40){
            hoverRoot.gameObject.SetActive(false);deckRoot.gameObject.SetActive(false);return;
        }
        if(!faces.TryGetValue(actor,out var face)){
            face=new CardPanel{root=RectUI(hoverRoot,"Ability cards",0,0,0,0)};
            faces.Add(actor,face);
        }
        if(activeFace!=face){
            if(activeFace!=null&&activeFace.root)activeFace.root.gameObject.SetActive(false);
            activeFace=face;face.root.gameObject.SetActive(true);
        }
        bool player=actor.Type==CActor.EType.Player;
        float w=Mathf.Clamp(Screen.width*.143f,204,304),h=w*.64f;
        if(player)PlayerFaces(actor,rect,face);
        else {
            var current=Current(actor);
            var extra=ListOf(live,"ScenarioScripts").FirstOrDefault(o=>Get(o,"_boss")==actor);
            var nextCard=extra==null?null:new[]{Get(extra,"_bossCard"),Get(extra,"_monsterCard")}.OfType<CMonsterAbilityCard>().FirstOrDefault(c=>c!=current);
            bool dual=nextCard!=null;
            if(!dual&&current!=null&&!current.Shuffle&&(actor as CEnemyActor)?.OverrideRoundAbilityCard==null)
                nextCard=actor.MonsterClass.AbilityCards.FirstOrDefault(c=>c!=current);
            var native=ActiveRect(Get(panel,"currentTurnCard"))??ActiveRect(Get(panel,"currentTurnCardHolder"));
            bool below=!Choosing&&native;
            if(below&&dual)nextCard=null;
            bool cardVisible=current!=null&&(!below||nextCard!=null);
            hoverRoot.gameObject.SetActive(cardVisible);
            if(cardVisible){
                var bounds=BoundsOf(native);
                if(below){
                    w=Mathf.Min(w,(bounds.yMin-38)/.64f);
                    h=w*.64f;
                }
                if(w<100){hoverRoot.gameObject.SetActive(false);}
                else{
                    float total=below||nextCard==null?h+24:2*h+54;
                    if(below)Pin(hoverRoot,bounds.center.x-w/2,bounds.yMin-total-7,w,total);
                    else Pin(hoverRoot,rect.xMax+w+18<Screen.width?rect.xMax+12:rect.xMin-w-12,rect.center.y-total+46,w,total);
                    if(face.choosing!=Choosing||face.below!=below||face.current!=current||face.next!=nextCard||face.spent!=Spent(actor)||Mathf.Abs(face.width-w)>1){
                        Empty(face.root);face.current=current;face.next=nextCard;face.spent=Spent(actor);face.width=w;face.below=below;face.choosing=Choosing;
                        if(!below)MonsterFace(face.root,actor,current,0,total-h-24,w,h,Spent(actor)?"本轮已行动":Choosing||actor.MonsterClass.RoundAbilityCard==null?"本轮预计":"本轮行动");
                        if(nextCard!=null)MonsterFace(face.root,actor,nextCard,0,0,w,h,dual?"额外行动":"下轮预计");
                    }
                }
            }else face.current=null;
        }
        var deck=DeckOf(actor);
        deckRoot.gameObject.SetActive(deck!=null||player);
        if(deck==null&&!player)return;
        if(deck==null)deck=emptyDeck;
        int count=deck.Count;
        int cols=Math.Min(12,Math.Max(count,1));
        float step=Mathf.Clamp(Screen.width/48f,32f,44f);
        bool note=player;
        float width=Math.Max(note?305:0,cols*step),height=step*Mathf.Ceil(count/(float)cols)+(note?48:0);
        Pin(deckRoot,inspect.center.x-width/2,inspect.yMin-height-5,width,height);
        UpdateHighlight(actor,deck);
        if(!deckPanels.TryGetValue(deck,out var view)){
            view=new DeckPanel{root=RectUI(deckRoot,"Modifiers",0,0,width,height)};
            deckPanels.Add(deck,view);
        }
        if(activeDeck!=view){
            if(activeDeck!=null)activeDeck.root.gameObject.SetActive(false);
            activeDeck=view;view.root.gameObject.SetActive(true);
        }
        if(deckActor==actor&&view.cards.Count==count&&view.step==step&&Time.unscaledTime<deckCheck)return;
        deckActor=actor;
        if(view.step!=step){
            Empty(view.root);view.cards.Clear();view.borders.Clear();view.rest=null;view.step=step;
        }
        Place(view.root,0,0,width,height);
        if(player){
            var text="短休  "+Rest(actor);
            if(!view.rest){
                view.rest=Label(view.root,text,0,0,width,47,16,TextAnchor.MiddleCenter,gold);
                view.rest.gameObject.AddComponent<UnityEngine.UI.Outline>().effectColor=Color.black;
            }else view.rest.text=text;
        }
        // Reuse the game card faces and limit creation on first hover.
        int budget=3;
        for(int i=count;i<view.borders.Count;i++)view.borders[i].gameObject.SetActive(false);
        for(int i=0;i<count;i++){
            if(i==view.cards.Count){
                if(budget==0)break;
                view.borders.Add(Image(view.root,0,0,step-2,step-2,Color.clear));
                view.cards.Add(null);
            }
            var border=view.borders[i];
            int rowSize=Math.Min(cols,count-i/cols*cols);
            Place(border.rectTransform,(width-rowSize*step)/2+i%cols*step,height-step-i/cols*step,step-2,step-2);
            bool marked=deck==forecastDeck&&!PlayerTargeting&&consumers.TryGetValue(i,out var owner)&&owner==actor;
            border.color=marked?(used.Contains(i)?new Color(1,.77f,.08f):new Color(.2f,.72f,1)):new Color(.31f,.29f,.24f);
            if(view.cards[i]==deck[i]){border.gameObject.SetActive(true);continue;}
            if(budget==0){border.gameObject.SetActive(false);continue;}
            budget--;
            border.gameObject.SetActive(true);
            Empty(border.transform);
            ModifierFace(border.transform,deck[i],3,3,step-8);
            view.cards[i]=deck[i];
        }
        deckCheck=view.cards.Count<count||budget==0?0:Time.unscaledTime+.25f;
    }
    readonly List<AttackModifierYMLData> emptyDeck=new List<AttackModifierYMLData>();
    float deckCheck;
    void PlayerFaces(CActor actor,Rect bar,CardPanel view){
        var hero=actor.Class as CCharacterClass;
        if(hero==null)return;
        var hand=ListOf(hero,"m_RoundAbilityCards").OfType<CAbilityCard>().ToList();
        var locked=hero.RoundAbilityCardsSelectedInCardSelection;
        if(locked!=null&&locked.Count>0&&(hand.Count==0||!Choosing||actor.InitiativeLockedDuringRound.HasValue))hand=locked.ToList();
        var lead=hero.InitiativeAbilityCard;
        if(lead!=null&&hand.Remove(lead))hand.Insert(0,lead);
        float width=Mathf.Clamp(Screen.width*.115f,165,250),height=width*1.41f;
        float span=hand.Count*(width+5);
        Pin(hoverRoot,bar.xMax+span+12<Screen.width?bar.xMax+12:bar.xMin-span-12,bar.center.y-height+32,span,height);
        hoverRoot.gameObject.SetActive(hand.Count>0);
        if(view.width==width&&view.hand.SequenceEqual(hand))return;
        view.width=width;view.hand.Clear();view.hand.AddRange(hand);Empty(view.root);
        if(hand.Count==0)return;
        for(int i=0;i<hand.Count;i++){
            AbilityCardUI ui=null;
            try{
                var prefab=PersistentData.GetAbilityCardPrefab(hand[i].GetAbilityCardYML,hero);
                if(!prefab)continue;
                var face=prefab.GetComponent<AbilityCardUI>();
                if(!face)continue;
                ui=Instantiate(face,view.root,false);
                ui.gameObject.SetActive(true);
                ui.Init(hand[i],true,null);
                ui.ToggleFullCard(true);
                var rt=(RectTransform)ui.transform;
                Fit(rt,i*(width+5),0,width,height);
                Passive(rt);
            }catch(Exception e){if(ui)Destroy(ui.gameObject);Fail(e);}
        }
    }
}
