using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using ScenarioRuleLibrary;

public sealed partial class Viewer {
    sealed class Entry {
        public string from,to,method,mods;
        public int round,order,kind,value;
        public bool indirect;
    }
    readonly List<Entry> logs=new List<Entry>();
    readonly Dictionary<string,string> names=new Dictionary<string,string>();
    readonly Dictionary<string,int> teams=new Dictionary<string,int>();
    readonly HashSet<string> heroes=new HashSet<string>();
    readonly HashSet<string> dead=new HashSet<string>();
    void Remember(CActor a){
        string id=Id(a);
        if(id=="")return;
        names[id]=Name(a);
        portraitKeys[id]=Tuple.Create(a.Class?.ID??"",a.IsElite);
        teams[id]=a.IsEnemyMonsterType?1:0;
        if(a.Type==CActor.EType.Player)heroes.Add(id);
        if(a.IsDead)dead.Add(id);else dead.Remove(id);
    }
    string Who(string id)=>names.TryGetValue(id,out var n)?n:"环境 / 来源未定";
    string expanded,detail;
    int metric;
    bool indirect,npcs;
    static string Clean(string s)=>Regex.Replace(Regex.Replace(s,@"<sprite\s+name=['""]?Shuffle[^>]*>"," ↻ 洗牌"),"<[^>]*>","").Trim();
    static int Order(object e)=>N(Get(e,"BaseData"),"EventOrder");
    object lastStats,lastRecord;
    int lastCount;
    void ReadStats(object game,object state){
        var stats=Get(state,"Stats");
        if(stats==null)return;
        foreach(string key in new[]{"ExhaustedPlayers","DeadEnemies","DeadEnemy2Monsters","DeadHeroSummons","DeadAllyMonsters","DeadObjects"})
            foreach(var unit in ListOf(game,key).OfType<CActor>()){Remember(unit);dead.Add(Id(unit));}
        var groups=new List<object>();
        if(Get(stats,"m_PlayerStats") is IDictionary p)groups.AddRange(p.Values.Cast<object>());
        var monsters=Get(stats,"m_MonsterStats");
        if(monsters!=null)groups.Add(monsters);
        if(groups.Count==0)return;
        var events=Get(Get(state,"ScenarioEventLog"),"Events") as IList;
        var tail=events!=null&&events.Count>0?events[events.Count-1]:null;
        int count=0;
        foreach(var g in groups)foreach(var list in new[]{"DamageDealt","DamageReceived","Heals","Kills","Deaths","Modifiers","RemovedCondition","Abilities"})
            count+=(Get(g,list) as ICollection)?.Count??0;
        if(lastStats==stats&&lastRecord==tail&&lastCount==count&&tail!=null)return;
        var rolls=new List<object>();
        var marks=new SortedDictionary<int,List<Action>>();
        var wounds=new Dictionary<string,string>();
        var pushes=new Dictionary<string,string>();
        void Add(int order,Action op){
            if(!marks.TryGetValue(order,out var list))marks[order]=list=new List<Action>();
            list.Add(op);
        }
        void Mark(object a,int order,int r){
            int t=N(a,"AbilityType");
            bool bleed=t==14||ListOf(a,"AddedNegativeConditionData").Any(x=>N(x,"AddedConditionType")==14);
            if(!bleed&&t!=34&&t!=35)return;
            var src=S(a,"MainActorGUID");
            foreach(var target in ListOf(a,"TargetGUIDs").OfType<string>()){
                Add(order,()=>{
                    if(bleed&&!wounds.ContainsKey(target))wounds[target]=src;
                    if(t==34||t==35)pushes[r+"/"+target]=src;
                });
            }
        }
        foreach(var e in ListOf(Get(state,"ScenarioEventLog"),"Events")){
            if(e==null)continue;
            string type=e.GetType().Name;
            if(type!="SEventAbilityCondition"&&type!="SEventAbilityAttack"&&type!="SEventActorRemovedCondition")continue;
            var a=Get(e,"BaseData");
            int order=N(e,"EventOrder");
            if(type=="SEventActorRemovedCondition"){
                if(N(e,"NegativeCondition")==2)Add(order,()=>wounds.Remove(S(a,"MainActorGuid")));
            }else if(Yes(a,"HasHappened"))Mark(a,order,N(e,"Round"));
        }
        var raw=new List<object>();
        foreach(var g in groups){
            rolls.AddRange(ListOf(g,"Modifiers"));
            foreach(var a in ListOf(g,"Abilities"))if(Yes(a,"HasHappened"))Mark(Get(a,"ActionData"),Order(a),N(Get(a,"BaseData"),"Round"));
            foreach(var e in ListOf(g,"RemovedCondition"))if(N(e,"NegativeCondition")==2)
                Add(Order(e),()=>wounds.Remove(S(Get(e,"ActionData"),"MainActorGUID")));
            foreach(string list in new[]{"DamageDealt","DamageReceived","Heals","Kills","Deaths"})raw.AddRange(ListOf(g,list));
        }
        var nextLog=new List<Entry>();
        var credited=new HashSet<string>();
        var applied=new Dictionary<string,Entry>();
        var lastRoll=new Dictionary<string,int>();
        var timeline=marks.ToArray();int cursor=0;
        foreach(var e in raw.OrderBy(Order).ThenBy(x=>Get(x,"CauseOfDeath")!=null)){
            var basis=Get(e,"BaseData");var a=Get(e,"ActionData");
            int order=Order(e),r=N(basis,"Round");
            while(cursor<timeline.Length&&timeline[cursor].Key<=order)
                foreach(var op in timeline[cursor++].Value)op();
            string src=S(a,"SecondaryActorGUID"),dst=S(a,"MainActorGUID"),tag=r+"/"+order+"/"+dst;
            if(dst=="")continue;
            var death=Get(e,"CauseOfDeath");
            bool kill=death!=null,heal=Get(e,"HealAmount")!=null;
            int cause=N(e,"CauseOfDamage"),ability=N(a,"AbilityType");
            int value=kill?1:N(e,heal?"HealAmount":"FinalDamageAmount");
            if(value<=0)continue;
            string skill=S(a,"ActingAbilityName"),mods="";
            bool env=cause==1||cause==7||cause==8||ability==9||kill&&(N(e,"CauseOfDeath")==9||N(e,"CauseOfDeath")==11);
            bool bleed=cause==4||skill=="GameStateWoundAbility";
            string action=heal?"治疗":kill?"击杀":bleed?"流血":cause==1?"陷阱":cause==7?"有害地形":cause==8?"场景伤害":ability==8?"反击":ability==2||cause==2?"攻击":"直接伤害";
            string method=action+(string.IsNullOrEmpty(skill)||bleed?"":" · "+Title(skill));
            if(kill&&applied.TryGetValue(tag,out var fatal)){
                src=fatal.from;env=fatal.indirect;method=fatal.method;mods=fatal.mods;
            }else if(bleed){
                if(src==""||src==dst)src=wounds.TryGetValue(dst,out var owner)?owner:"";
                if(src=="")env=true;
            }else if(env&&(src==""||src==dst)){
                if(pushes.TryGetValue(r+"/"+dst,out var mover)){src=mover;method+=" · 位移归属推定";}
                else src="";
            }else if(cause==5)src=dst;
            if(!credited.Add(tag+"/"+src+"/"+kill+"/"+heal+"/"+value))continue;
            bool self=src==dst;
            bool friendly=self||cause==6||teams.TryGetValue(src,out int s)&&teams.TryGetValue(dst,out int d)&&s==d;
            if(kill&&(friendly||src==""))continue;
            if(action=="攻击"){
                string first=S(a,"SecondaryActorClassID"),second=S(a,"MainActorClassID"),pair=first+"/"+second;
                lastRoll.TryGetValue(pair,out int start);
                var matched=rolls.Where(x=>{
                    if(Order(x)<=start||Order(x)>order||N(Get(x,"BaseData"),"Round")!=r)return false;
                    var q=Get(x,"ActionData");var f=S(q,"MainActorClassID");var t=S(q,"SecondaryActorClassID");
                    return f==first&&t==second||f==second&&t==first;
                }).Take(2).ToArray();
                if(matched.Length==1)mods=(Order(matched[0])==order?"修正 ":"修正（推定） ")+string.Join(" → ",ListOf(matched[0],"Modifier").Select(x=>Clean(x.ToString())));
                lastRoll[pair]=order;
            }
            var row=new Entry{from=src,to=dst,round=r,order=order,kind=kill?3:heal?1:friendly?4:0,value=value,method=method,mods=mods,indirect=env};
            if(!kill&&!heal){applied[tag]=row;pushes.Remove(r+"/"+dst);}
            nextLog.Add(row);
        }
        invalidate=true;logs.Clear();logs.AddRange(nextLog);lastStats=stats;lastRecord=tail;lastCount=count;
    }
}
