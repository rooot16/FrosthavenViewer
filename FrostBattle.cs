using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Linq;
using System.Text.RegularExpressions;

// Layout from the matching x64 Unity Mono runtime and ScenarioRuleLibrary metadata.
sealed class FrostBattle : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Region {
        public long start,allocation; public uint protection,pad; public long size;
        public uint state,access,kind,reserved;
    }
    [DllImport("kernel32")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32")] static extern bool ReadProcessMemory(IntPtr h,long start,byte[] output,IntPtr size,out IntPtr read);
    [DllImport("kernel32")] static extern IntPtr VirtualQueryEx(IntPtr h,long start,out Region region,IntPtr size);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    readonly IntPtr handle;
    long root;
    public void Dispose(){CloseHandle(handle);}
    public FrostBattle(Process game) {
        string file=game.MainModule.FileName;
        if(!String.Equals(Path.GetFileName(file),"Frosthaven.exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("仅支持 Frosthaven.exe");
        handle=OpenProcess(0x0410,false,game.Id); // QUERY_INFORMATION | VM_READ
        if(handle==IntPtr.Zero) throw new IOException("无法只读访问游戏进程。");
    }
    bool Copy(long p,byte[] bytes,int n){
        IntPtr read;
        return p>=65536 && ReadProcessMemory(handle,p,bytes,(IntPtr)n,out read) && read.ToInt64()==n;
    }
    byte[] Bytes(long p,int n){
        byte[] b=new byte[n];
        if(!Copy(p,b,n))throw new InvalidDataException();
        return b;
    }
    static long Q(byte[] b,int i){return BitConverter.ToInt64(b,i);}
    static int I(byte[] b,int i){return BitConverter.ToInt32(b,i);}
    long Ptr(long p){return Q(Bytes(p,8),0);}
    string ClassName(long obj){
        if(obj==0)return "";
        long klass=Ptr(Ptr(obj));
        byte[] n=Bytes(Ptr(klass+72),48);
        return Encoding.ASCII.GetString(n,0,Array.IndexOf(n,(byte)0)<0?48:Array.IndexOf(n,(byte)0));
    }
    // Unity Mono x64. Resolve instance fields once per live class, including its base classes.
    // Do not carry metadata addresses across process restarts.
    sealed class Layout {
        public readonly Dictionary<string,int> offsets=new Dictionary<string,int>();
        public int size;
    }
    readonly Dictionary<long,Layout> layouts=new Dictionary<long,Layout>();
    Layout Resolve(long klass,int depth){
        Layout result;
        if(layouts.TryGetValue(klass,out result))return result;
        if(!Aligned(klass)||depth>16)throw new InvalidDataException("无法识别 Mono 类型");
        var header=Bytes(klass,260);
        int count=I(header,256);
        if(count<0||count>4096)throw new InvalidDataException("无法读取 Mono 字段表");
        result=new Layout();
        long parent=Q(header,48);
        if(parent!=0){
            var inherited=Resolve(parent,depth+1);
            foreach(var pair in inherited.offsets)result.offsets.Add(pair.Key,pair.Value);
            result.size=inherited.size;
        }
        if(count>0){
            var table=Bytes(Q(header,152),count*32);
            for(int i=0;i<table.Length;i+=32){
                int offset=I(table,i+24);
                if(offset<16||offset>65528||Q(table,i+16)!=klass)continue;
                var raw=Bytes(Q(table,i+8),128);
                int length=Array.IndexOf(raw,(byte)0);
                if(length<=0)continue;
                string key=Encoding.UTF8.GetString(raw,0,length);
                if(key.StartsWith("<")&&key.EndsWith(">k__BackingField"))key=key.Substring(1,key.IndexOf('>')-1);
                result.offsets[key]=offset;
                result.size=Math.Max(result.size,offset+8);
            }
        }
        layouts.Add(klass,result);
        return result;
    }
    struct Fields {
        public Dictionary<string,int> offsets;
        public byte[] data;
        int Offset(string name){
            int pos;
            if(!offsets.TryGetValue(name,out pos))throw new InvalidDataException("找不到战局字段 "+name);
            return pos;
        }
        public long Ref(string name){return Q(data,Offset(name));}
        public int Int(string name,int delta=0){return I(data,Offset(name)+delta);}
        public bool Flag(string name){return data[Offset(name)]!=0;}
    }
    Fields ReadFields(long obj){
        var layout=Resolve(Ptr(Ptr(obj)),0);
        if(layout.size==0)throw new InvalidDataException("未读取到战局字段");
        return new Fields{data=Bytes(obj,layout.size),offsets=layout.offsets};
    }
    string Text(long str){
        if(str==0)return "";
        int n=I(Bytes(str+16,4),0);
        return n<=0||n>512?"":Encoding.Unicode.GetString(Bytes(str+20,n*2));
    }
    static bool Aligned(long p){return p>=65536 && p<0x800000000000 && (p&7)==0;}
    // Locate the ScenarioManager static block once. Its grid dimensions are followed
    // by CPathFinder, CTile[,] and CScenario. Verify both live class identities.
    bool Valid(long p){
        try {
            var b=Bytes(p,96);
            int w=I(b,56),h=I(b,60);
            return w>0&&h>0&&w<=1024&&h<=1024&&ClassName(Q(b,80))=="CScenario" &&
                ClassName(Q(b,32))=="ScenarioState" && Ptr(Q(b,72)+24)==w*h;
        }catch(InvalidDataException){return false;}
    }
    long lootStatic,lootScenario;
    long Locate(long domain=0){
        const int block=1024*1024;
        byte[] buf=new byte[block+96];
        Region r;
        for(long p=0;VirtualQueryEx(handle,p,out r,(IntPtr)48)!=IntPtr.Zero;p=r.start+r.size){
            if(r.size<=0||r.start+r.size<=p) break;
            if(r.state!=0x1000||r.kind!=0x20000||r.access!=4)continue;
            for(long a=r.start;a<r.start+r.size;a+=block){
                int n=(int)Math.Min(buf.Length,r.start+r.size-a);
                if(!Copy(a,buf,n))continue;
                for(int j=0;j+96<=n;j+=8){
                    if(domain!=0){
                        // MonoVTable shares the domain of ScenarioState. CLootDeck inherits Object's four virtual slots.
                        if(Q(buf,j+16)!=domain||!Aligned(Q(buf,j)))continue;
                        try{
                            long klass=Q(buf,j);
                            if(Ptr(klass)!=klass||Encoding.ASCII.GetString(Bytes(Ptr(klass+72),10))!="CLootDeck\0")continue;
                            long storage=Ptr(a+j+104);
                            if(Aligned(storage)&&ClassName(Ptr(storage+16))=="LootCard[]")return storage;
                        }catch(InvalidDataException){}
                        continue;
                    }
                    int w=I(buf,j+56),h=I(buf,j+60);
                    if(w<1||h<1||w>1024||h>1024||!Aligned(Q(buf,j+32))||
                       !Aligned(Q(buf,j+64))||!Aligned(Q(buf,j+72))||!Aligned(Q(buf,j+80))) continue;
                    if(Valid(a+j)) return a+j;
                }
            }
        }
        return 0;
    }
    IEnumerable<long> Items(long list){
        if(list==0)yield break;
        var head=Bytes(list+16,12);
        int n=I(head,8);
        if(n==0)yield break;
        if(n<0||n>4096||Ptr(Q(head,0)+24)<n)throw new InvalidDataException();
        var refs=Bytes(Q(head,0)+32,n*8);
        for(int i=0;i<n;i++){var obj=Q(refs,8*i);if(obj!=0)yield return obj;}
    }
    static readonly string[] kinds="None Move Attack Heal Damage Loot PreventDamage Shield Retaliate Trap Create RecoverLostCards Invisible Poison Wound Muddle Immobilize Disarm Curse Stun Strengthen Bless Consume Infuse RefreshItemCards RecoverDiscardedCards Summon Advantage Teleport Kill DisarmTrap DestroyObstacle Redirect AddTarget Push Pull AddHeal AddRange ControlActor AddAugment MergedCreateAttack MergedDestroyObstacleAttack MergedMoveAttack".Split(' ');
    // The rule library stores modifiers on the card and the unit's current stats on its class.
    object ActionData(long action,byte[] stats,int initiative,string name,bool shuffle){
        var actions=new List<object>();
        if(action!=0)foreach(long ability in Items(ReadFields(action).Ref("m_Abilities"))){
            var a=ReadFields(ability);
            int type=a.Int("AbilityType");
            string kind=type>=0&&type<kinds.Length?kinds[type]:ClassName(ability).Replace("CAbility","");
            int value=a.Int("m_Strength"),range=a.Int("m_Range")+a.Int("m_RangeBuff"),targets=a.Int("m_NumberTargets")+a.Int("m_TargetCountBuff");
            if(!a.Flag("StrengthIsBase"))value+=type==2||a.Flag("AddAttackBaseStat")?I(stats,68):type==1?I(stats,64):0;
            if(!a.Flag("RangeIsBase") && type==2)range+=I(stats,72);
            if(!a.Flag("TargetIsBase") && type==2)targets=I(stats,76);
            int filter=0;
            long filters=a.Ref("AbilityFilter");
            if(filters!=0)foreach(long f in Items(Ptr(filters+16))){
                var flags=Bytes(f+392,21);
                if(flags[20]==0)filter|=I(flags,0);
            }
            var area=new List<int[]>();
            long effect=a.Ref("AreaEffect");
            bool melee=false,flip=false;
            if(effect!=0){
                var e=Bytes(effect,35);
                melee=e[32]!=0;flip=e[33]!=0;
                if(melee)range=1;
                foreach(long hex in Items(Q(e,24))){
                    var cell=Bytes(hex+16,12);
                    int flags=I(cell,8);
                    if((flags&1)!=0)area.Add(new[]{I(cell,0),I(cell,4),flags});
                }
            }
            bool jump=type==1&&ClassName(ability)=="CAbilityMove"&&a.Flag("m_Jump");
            int pierce=type==2&&ClassName(ability)=="CAbilityAttack"?a.Int("Pierce"):0;
            actions.Add(new {kind,value,pierce,range=Math.Max(0,range),targets=Math.Max(1,targets),
                mode=a.Int("Targeting"),filter,area,melee,flip,jump,attached=a.Flag("m_IsSubAbility")||a.Flag("m_IsModifierAbility")||a.Flag("IsInlineSubAbility")});
        }
        return new {name,initiative,shuffle,actions};
    }
    object Card(long p,byte[] stats,Art art){
        if(p==0)return null;
        var b=ReadFields(p);
        long info=b.Ref("m_monsterCardYML");
        string name=info==0?"":Text(Ptr(info+32));
        if(name=="")name=Text(b.Ref("m_StringID"));
        if(name=="")name="行动牌 #"+b.Int("ID");
        return ActionData(b.Ref("m_Action"),stats,info==0?0:I(Bytes(info+44,4),0),art.Title(name),b.Flag("m_Shuffle"));
    }
    long Pool(long cls,Dictionary<string,long> classes){
        // CardsPoolClass may not be cached yet during selection.
        for(int n=0;n<2;n++){
            var monster=ReadFields(cls);
            long shared=monster.Ref("m_CardsPoolClass");
            if(shared!=0)return shared;
            long yml=monster.Ref("m_MonstersYML");
            if(yml!=0&&classes.TryGetValue(Text(Ptr(yml+64)),out shared))return shared;
            long normal=monster.Ref("m_NonEliteVariant");
            if(normal==0)return cls;
            cls=normal;
        }
        return cls;
    }
    object Basic(Fields c,byte[] stats){
        long actions=c.Ref("m_BaseActions");
        int level=c.Int("m_MonsterStatLevel");
        if(actions==0||level<0||level>=Ptr(actions+24))return null;
        long action=Ptr(actions+32+8*level);
        return action==0?null:ActionData(action,stats,0,"基础行动",false);
    }
    int ConditionMask(long list){
        if(list==0)return 0;
        byte[] head=Bytes(list+16,12);
        int count=I(head,8),mask=0;
        if(count<=0||count>64||Ptr(Q(head,0)+24)<count)return 0;
        var entries=Bytes(Q(head,0)+32,4*count);
        for(int i=0;i<count;i++)mask|=I(entries,i*4);
        return mask;
    }
    object TrapDetails(long prop,byte[] header,int standard){
        var trap=Bytes(prop+192,52);
        bool custom=trap[33]!=0||Text(Q(header,152))!="";
        return new {
            damage=trap[32]==0?0:custom?I(trap,36):standard,heal=I(trap,40),
            bad=ConditionMask(Q(trap,0)),good=ConditionMask(Q(trap,8)),
            radius=I(trap,44),splash=I(trap,48),nearby=ConditionMask(Q(trap,16))
        };
    }
    sealed class Room {
        public string name;
        public bool ice,water,hidden;
    }
    Room ReadRoom(long room,Dictionary<long,Room> rooms){
        if(room==0)return null;
        Room value;
        if(!rooms.TryGetValue(room,out value)){
            var b=Bytes(room,167);
            if(b[153]==0&&b[162]==0)
                value=new Room{hidden=b[152]==0,name=Text(Q(b,24)),water=b[164]!=0,ice=b[166]!=0};
            rooms.Add(room,value);
        }
        return value;
    }
    Room PlayableRoom(long room,long hex,Dictionary<long,Room> rooms){
        var visible=ReadRoom(room,rooms);
        if(visible==null||hex==0)return null;
        // CMapTile.Flags: test each side separately where rooms share a tile.
        const int Blocked=1, Edge=2;
        return (I(Bytes(hex+40,4),0)&(Blocked|Edge))==0?visible:null;
    }
    sealed class Mission {
        public int number;
        public long dualScript,dualBoss;
        public readonly Dictionary<long,string> elements=new Dictionary<long,string>();
        public readonly Dictionary<long,long> props=new Dictionary<long,long>();
    }
    Mission ReadMission(Fields live,Fields scenario){
        var mission=new Mission();
        try{
            string id=Text(scenario.Ref("m_ID"))+" "+Text(live.Ref("ID"))+" "+Text(live.Ref("Name"));
            var match=Regex.Match(id,@"(?i)(?:FH_?(?:Scenario_Campaign_)?|FS_)(\d{1,3})(?!\d)");
            if(match.Success)mission.number=int.Parse(match.Groups[1].Value);
            foreach(long script in Items(live.Ref("ScenarioScripts"))){
                var type=ClassName(script);
                var key=Regex.Match(type,@"^ScenarioScript_FH(\d+)$");
                if(!key.Success)continue;
                mission.number=int.Parse(key.Groups[1].Value);
                if(mission.number==68||mission.number==83){
                    mission.dualScript=script;
                    mission.dualBoss=ReadFields(script).Ref("_boss");
                    break;
                }
                if(mission.number!=67)continue;
                var fields=ReadFields(script);
                var points=Items(fields.Ref("_elementTiles")).ToArray();
                long values=fields.Ref("_elements");
                if(values==0||points.Length!=Ptr(values+24))break;
                string[] icons={"fire","ice","air","earth","light","dark"};
                for(int i=0;i<points.Length;i++){
                    int element=I(Bytes(values+32+i*4,4),0);
                    if(element>=0&&element<icons.Length)mission.elements[Ptr(points[i]+16)]=icons[element];
                }
                break;
            }
        }catch(InvalidDataException){}
        return mission;
    }
    // FH068 and FH083 share BossHasMonsterCardExtraTurnScenarioScript.
    // Its first-turn flags clear when the game advances to the second initiative.
    object DualTurn(Mission mission,long unit,long cls,byte[] stats,Dictionary<string,long> classes,Art art){
        var script=ReadFields(mission.dualScript);
        long bossClass=script.Ref("BossClass"),monsterClass=script.Ref("_monsterClass");
        if(monsterClass==0)monsterClass=cls;
        long boss=0,monster=0;
        if(bossClass!=0)boss=ReadFields(Pool(bossClass,classes)).Ref("m_RoundAbilityCard");
        var normal=ReadFields(Pool(monsterClass,classes));
        monster=normal.Ref("m_RoundAbilityCard");
        bool bossFirst=script.Flag("_bossIsFirst"),monsterFirst=script.Flag("_monsterIsFirst");
        if(bossFirst||monsterFirst){
            // The script holds the exact two cards, including class overrides.
            boss=script.Ref("_bossCard");
            monster=script.Ref("_monsterCard");
        }
        bool bossPredicted=boss==0,monsterPredicted=monster==0;
        if(bossPredicted&&bossClass!=0)
            boss=Items(ReadFields(Pool(bossClass,classes)).Ref("m_AbilityCards")).FirstOrDefault();
        if(monsterPredicted)monster=Items(normal.Ref("m_AbilityCards")).FirstOrDefault();
        long special=ReadFields(unit).Ref("OverrideRoundAbilityCard");
        string remaining="";
        if(!bossFirst&&!monsterFirst&&!bossPredicted&&!monsterPredicted)
            remaining=special==boss?"boss":"monster";
        return new {bossCard=Card(boss,stats,art),monsterCard=Card(monster,stats,art),
                    bossPredicted,monsterPredicted,remaining,bossFirst,monsterFirst};
    }
    void AddObjectives(Mission mission,Fields scenario,HashSet<long> visible,HashSet<long> hidden,List<object> rows,Art art){
        foreach(long unit in Items(scenario.Ref("m_Objects"))){
            var a=ReadFields(unit);
            long prop=a.Ref("m_PropAttachedTo");
            if(prop!=0&&!mission.props.ContainsKey(unit))mission.props[unit]=prop;
        }
        foreach(var pair in mission.props){
            var a=ReadFields(pair.Key);
            long pos=a.Ref("m_ArrayIndex");
            if(!visible.Contains(pos)||a.Int("m_Health")<=0||a.Flag("PhasedOut")||a.Flag("Deactivated"))continue;
            var prop=ReadFields(pair.Value);
            long info=prop.Ref("PropHealthDetails");
            if(info==0)continue;
            var details=ReadFields(info);
            if(!details.Flag("HasHealth"))continue;
            int faction=a.Int("m_Type");
            bool core=mission.number==67;
            string key=Text(details.Ref("CustomLocKey"));
            string title=core?"元素核心基座":art.Title(key);
            if(title==""||title==key)title=core?"元素核心基座":"场景目标";
            string image;
            if(!mission.elements.TryGetValue(pos,out image))image=core?"wild":"propquest";
            int focus=core?1:99;
            long cls=a.Ref("m_Class");
            if(!core&&cls!=0&&ClassName(cls)=="CMonsterClass"){
                var monster=ReadFields(cls);
                if(monster.Flag("m_FocusingInitiative"))focus=monster.Int("m_FocusingInitiative",4);
            }
            rows.Add(new {id=rows.Count,objective=true,name=title,displayName=title,portrait=image,
                x=a.Int("m_ArrayIndex"),y=a.Int("m_ArrayIndex",4),hidden=hidden.Contains(pos),
                player=false,enemy=!core&&(faction==1||faction==4),ignoreFocus=details.Flag("IgnoredByAIFocus")||(!core&&faction>=5),
                hp=a.Int("m_Health"),max=a.Int("m_MaxHealth"),shield=a.Flag("CachedShieldNeutralized")?0:a.Int("CachedShieldValue"),
                initiative=focus,core});
        }
    }
    object[] ReadCell(Mission mission,Fields t,Room first,Room second,int standard){
        bool water=t.Flag("TreatAsWater")||(first!=null&&first.water)||(second!=null&&second.water);
        bool ice=t.Flag("TreatAsIce")||(first!=null&&first.ice)||(second!=null&&second.ice);
        bool difficult=t.Flag("TreatAsDifficult"),hazard=t.Flag("TreatAsHazardous"),block=false,trap=false,solid=false;
        var items=new List<object>();
        foreach(var prop in Items(t.Ref("m_Props"))){
            var h=Bytes(prop,192);
            if(h[178]!=0)continue;
            if(Q(h,136)!=0&&Q(h,128)!=0&&ClassName(Q(h,136))=="CObjectActor")
                mission.props[Q(h,136)]=prop;
            string kind=ClassName(prop);
            int type=I(h,172);
            object effects=null;
            bool los=false,high=false;
            if(kind=="CObjectTrap"){
                if(h[177]!=0||Q(h,136)!=0)continue;
                type=9;trap=true;effects=TrapDetails(prop,h,standard);
            }else if(kind=="CObjectObstacle"||kind=="CObjectSnowRock"){
                type=10;block=true;
                var flags=Bytes(prop+201,2);
                high=flags[0]!=0;los=flags[1]!=0;solid|=high;
            }else if(kind=="CObjectHazardousTerrain"||type==15||type==18){
                hazard=true;if(type!=18)type=15;
            }else if(kind=="CObjectIceTerrain"||type==25){
                ice=true;type=25;
            }else if(type==16){
                water=true;if(kind=="CObjectDifficultTerrain")difficult=true;
            }else if(kind=="CObjectDifficultTerrain"||type==17||type==26){
                difficult=true;if(type!=26)type=17;
            }else if(type!=4&&type!=6&&type!=7&&type!=8&&type!=13&&type!=14&&type!=19&&type!=20&&type!=22&&type!=28)continue;
            items.Add(new {type,prefab=Text(Q(h,24)),effects,los,high});
        }
        int terrain=solid?7:block?1:trap?2:hazard?3:water?4:ice?5:difficult?6:0;
        int layers=(water?1:0)|(ice?2:0)|(difficult?4:0)|(hazard?8:0);
        return new object[]{t.Int("m_ArrayIndex"),t.Int("m_ArrayIndex",4),terrain,items,(first??second).name,layers,(first??second).hidden};
    }
    // DrawNext indexes AllCards, which the campaign can replace independently of the deck order.
    int[][] LootDefinitions(long state,int[] deck){
        if(deck.Length==0)return new int[0][];
        try{
            if(lootScenario!=state){
                long domain=Ptr(Ptr(state)+16);
                lootStatic=Aligned(domain)?Locate(domain):0;
                lootScenario=state;
            }
            if(lootStatic==0)return null;
            long table=Ptr(lootStatic);
            if(table==0||Ptr(table+24)==0)table=Ptr(lootStatic+16);
            if(ClassName(table)!="LootCard[]")return null;
            long count=Ptr(table+24);
            if(count<=deck.Max()||count>4096)return null;
            // Mono value-type arrays omit the object header. LootCard has a 32-byte stride.
            var bytes=Bytes(table+32,32*(deck.Max()+1));
            var result=new List<int[]>();
            foreach(int id in deck){
                int offset=id*32;
                int type=I(bytes,offset),amount=I(bytes,offset+4),bonus=I(bytes,offset+8);
                if(type<1||type>11||amount<0||amount>5||bonus<0)return null;
                result.Add(new[]{type,amount,bonus});
            }
            return result.ToArray();
        }catch(InvalidDataException){return null;}
    }
    // The zero delimiter separates available loot from cards already taken.
    int[] RemainingLoot(Fields live){
        long list=live.Ref("LootDeck");
        if(list==0)return new int[0];
        byte[] head=Bytes(list+16,12);
        int n=I(head,8);
        if(n==0)return new int[0];
        if(n<0||n>4096||Ptr(Q(head,0)+24)<n)throw new InvalidDataException();
        return Bytes(Q(head,0)+32,n).TakeWhile(id=>id!=0).Select(id=>(int)id).ToArray();
    }
    string PlayerCardTitle(long ptr,Art art){
        string raw=Text(Ptr(ptr+24));
        int number;
        if(int.TryParse(raw,out number))return art.HeroCardName(number)??raw;
        string title=art.Title(raw);
        if(title.Contains("_character_ability_cards_")){
            string alias=title.TrimStart('0');
            string translated=art.Title(alias);
            if(translated==alias)translated=art.Title(alias.PadLeft(alias.Length+Math.Max(0,3-alias.IndexOf('_')),'0'));
            if(!translated.Contains("_character_ability_cards_"))title=translated;
        }
        return title;
    }
    // Copy the live generator once. Only the local seed array advances during simulation.
    sealed class RandomCopy {
        public int a,b;
        public int[] seeds=new int[56];
        public int Next(int count){
            a=a%55+1;b=b%55+1;
            int sample=seeds[a]-seeds[b];
            if(sample==int.MaxValue)sample--;
            if(sample<0)sample+=int.MaxValue;
            seeds[a]=sample;
            return (int)(sample*(1.0/int.MaxValue)*count);
        }
    }
    RandomCopy CopyRandom(long rng){
        if(rng==0)return null;
        var random=ReadFields(rng);
        long array=random.Ref("SeedArray");
        int a=random.Int("inext"),b=random.Int("inextp");
        if(a<0||a>55||b<0||b>55||Ptr(array+24)!=56)return null;
        var copy=new RandomCopy{a=a,b=b};
        Buffer.BlockCopy(Bytes(array+32,56*4),0,copy.seeds,0,56*4);
        return copy;
    }
    string ShortRestPreview(Fields live,Fields state,Fields actor,Art art){
        try{
            var discarded=Items(state.Ref("m_DiscardedAbilityCards")).ToList();
            if(live.Flag("FreeShortRest")||live.Flag("FreeShortRestButMuddle"))return "免费短休，无需烧牌";
            if(actor.Flag("UseTakenPileForShortRest")||state.Flag("m_ImprovedShortRest"))
                return "特殊短休，暂不预测";
            if(discarded.Count<2)return "弃牌不足两张";
            if(state.Flag("m_ExcludedCardsFromShortRest")){
                var excluded=new HashSet<long>(Items(state.Ref("m_ExcludedFromShortRestAbilityCards")));
                discarded.RemoveAll(excluded.Contains);
            }
            if(discarded.Count==0)return "没有可烧的弃牌";
            var cards=discarded.OrderBy(p=>ReadFields(p).Int("ID")).ToArray();
            int index=0;
            if(cards.Length>1){
                var rng=CopyRandom(live.Ref("m_ScenarioRNG"));
                if(rng==null)return "随机数尚未就绪";
                index=rng.Next(cards.Length);
            }
            long card=cards[index];
            string title=PlayerCardTitle(card,art);
            int number;
            if(int.TryParse(title,out number)||string.IsNullOrEmpty(title)||title.Contains("_character_ability_cards_"))
                title=art.HeroCardName(ReadFields(card).Int("ID"));
            return title??"暂未读取到牌名";
        }catch(InvalidDataException){return "暂时无法读取";}
    }
    object ReadSelection(Fields live,long unit,long cls,Art art,ref int initiative,out int secondary){
        bool locked=initiative!=999;
        var state=ReadFields(cls);
        var actor=ReadFields(unit);
        bool rest=state.Flag("m_LongRest")||actor.Flag("IsLongRestSelected");
        bool slow=actor.Int("m_Agility")==2;
        long lead=state.Ref("m_InitiativeAbilityCard"),other=state.Ref("m_SubInitiativeAbilityCard");
        var committed=Items(state.Ref("m_RoundAbilityCardsSelectedInCardSelection")).ToList();
        var round=Items(state.Ref("m_RoundAbilityCards")).ToList();
        var chosen=committed.Count>0&&(locked||round.Count==0)?committed:round;
        if(lead!=0 && chosen.Contains(lead)){chosen.Remove(lead);chosen.Insert(0,lead);}
        if(other!=0 && chosen.Count>1 && other!=chosen[0] && chosen.Contains(other)){
            chosen.Remove(other);chosen.Insert(1,other);
        }
        var cards=new List<object>();
        secondary=999;
        int primary=999;
        if(!rest)foreach(long ptr in chosen){
            int speed=I(Bytes(ptr+64,4),0);
            if(cards.Count==0)primary=speed;
            else if(cards.Count==1)secondary=speed;
            string title=PlayerCardTitle(ptr,art);
            cards.Add(new {title,speed});
        }
        if(!locked){
            int bonus=state.Flag("m_TempInitiativeBonus")?state.Int("m_TempInitiativeBonus",4):0;
            int value=state.Flag("m_TempSetInitiative")?state.Int("m_TempSetInitiative",4):rest?99:primary;
            if(value!=999)initiative=value+bonus+(slow&&!rest?30:0);
        }
        return new {cards,rest,slow,locked,shortRest=ShortRestPreview(live,state,actor,art),confirmed=committed.Count>0};
    }
    object PlayerDraws(long unit,Art art){
        long cls=ReadFields(unit).Ref("m_Class");
        if(cls==0)return null;
        var cards=new List<object>();
        foreach(long card in Items(ReadFields(cls).Ref("m_AttackModifierCards"))){
            var b=Bytes(card,132);
            // Nullable<bool> stores hasValue followed by value in this Mono build.
            cards.Add(new {id=Text(Q(b,24)),math=Text(Q(b,32)),
                rolling=b[130]!=0&&b[131]!=0,shuffle=b[128]!=0&&b[129]!=0});
        }
        string name=Text(Ptr(cls+16));return new {name,displayName=art.UnitTitle(name),cards};
    }
    string[] EnemyDraws(long managerState,int offset){
        long deck=managerState==0?0:Ptr(managerState+offset);
        return deck==0?new string[0]:Items(Ptr(deck+24)).Select(Text).ToArray();
    }
    public object Sample(Art art){
        if(root!=0&&!Valid(root))root=0;
        if(root==0)root=Locate();
        if(root==0||!Valid(root))return null;
        var manager=Bytes(root,96);
        long state=Q(manager,32),game=Q(manager,80),tiles=Q(manager,72);
        var live=ReadFields(state);
        var scenario=ReadFields(game);
        var mission=ReadMission(live,scenario);
        List<string> rules;
        art.scenarioRules.TryGetValue(mission.number,out rules);
        int round=live.Int("RoundNumber"),size=I(manager,56)*I(manager,60);
        if(size<=0||size>1024*1024)throw new InvalidDataException();
        var refs=Bytes(tiles+32,size*8);
        var rooms=new Dictionary<long,Room>();
        long setup=live.Ref("ScenarioSetup");
        string scene=Text(live.Ref("BackgroundSceneName"));
        int standard=setup==0?-1:I(Bytes(setup+108,4),0);
        int hazardDamage=setup==0?-1:I(Bytes(setup+112,4),0);
        var cells=new List<object[]>();
        var visible=new HashSet<long>();
        var hiddenTiles=new HashSet<long>();
        for(int i=0;i<refs.Length;i+=8){
            long tile=Q(refs,i);
            if(tile==0)continue;
            var t=ReadFields(tile);
            var first=PlayableRoom(t.Ref("m_HexMap"),t.Ref("m_Hex"),rooms);
            var second=PlayableRoom(t.Ref("m_Hex2Map"),t.Ref("m_Hex2"),rooms);
            if(first==null&&second==null)continue;
            // Shared tiles stay active while either playable side is revealed.
            bool hidden=(first==null||first.hidden)&&(second==null||second.hidden);
            if(hidden)hiddenTiles.Add(t.Ref("m_ArrayIndex"));
            else{
                if(first!=null&&first.hidden)first=null;
                if(second!=null&&second.hidden)second=null;
            }
            cells.Add(ReadCell(mission,t,first,second,standard));
            visible.Add(t.Ref("m_ArrayIndex"));
        }
        var classes=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        long managerState=live.Ref("EnemyClassManager");
        if(managerState!=0)foreach(var entry in Items(Ptr(managerState+48))){
            long cached=Ptr(entry+40);
            if(cached!=0)classes[Text(Ptr(entry+16))]=cached;
        }
        var groups=new[]{"m_Players","m_Enemies","m_HeroSummons","m_AllyMonsters","m_Enemy2Monsters","m_NeutralMonsters"};
        for(int slot=1;slot<groups.Length;slot++)foreach(long unit in Items(scenario.Ref(groups[slot]))){
            long original=ReadFields(unit).Ref("m_Class");
            if(original!=0)classes[Text(Ptr(original+16))]=original;
        }
        classes.Remove("");
        var players=Items(scenario.Ref(groups[0])).Select(u=>PlayerDraws(u,art)).Where(p=>p!=null).ToArray();
        var loot=RemainingLoot(live);
        var lootCards=LootDefinitions(state,loot);
        long party=live.Ref("Players");
        int partySize=party==0?players.Length:I(Bytes(party+24,4),0);
        bool lootChoice=false;
        try{lootChoice=Items(party).Any(player=>ReadFields(player).Flag("HasLootCardAdvantage"));}
        catch(InvalidDataException){}
        var placed=new HashSet<long>();
        var rows=new List<object>();
        for(int slot=0;slot<groups.Length;slot++)foreach(long unit in Items(scenario.Ref(groups[slot]))){
            var a=ReadFields(unit);
            if(a.Flag("PhasedOut")||a.Flag("Deactivated")||!visible.Contains(a.Ref("m_ArrayIndex")))continue;
            bool player=slot==0;
            long cls=a.Ref("m_Class")!=0?a.Ref("m_Class"):a.Ref("ClassOverride");
            if(cls==0)continue;
            string name=Text(Ptr(cls+16));
            bool boss=false,elite=false,predicted=false,flying=a.Flag("Flying");
            string reason="无怪物牌组";
            object current=null,upcoming=null,dual=null;
            int conditions=0;
            int positive=0,innatePierce=0,baseShield=0;
            bool invisible=false,advantage=false,defensive=false,immune=false;
            int standee=ClassName(unit)=="CEnemyActor"?a.Int("StandeeID"):999;
            bool targetedAdv=false,targetedDis=false;
            if(a.Ref("AttackSummary")!=0){
                var target=Bytes(a.Ref("AttackSummary"),250);
                if(Q(target,24)==unit&&target[244]!=0){
                    targetedDis=target[248]!=0;
                    targetedAdv=target[249]!=0;
                }
            }
            long tokens=a.Ref("m_Tokens");
            if(tokens!=0){
                foreach(long pair in Items(Ptr(tokens+32))){
                    var debuff=Bytes(pair+16,21);
                    if(debuff[20]==0)conditions|=I(debuff,0);
                }
                foreach(long pair in Items(Ptr(tokens+24)))positive|=I(Bytes(pair+24,4),0);
                invisible=(positive&1)!=0;
            }
            if(!player&&ClassName(cls)=="CMonsterClass"){
                var c=ReadFields(cls);
                boss=c.Flag("m_Boss");elite=c.Ref("m_NonEliteVariant")!=0;
                var stats=c.Ref("m_CurrentMonsterStat")==0?new byte[110]:Bytes(c.Ref("m_CurrentMonsterStat"),110);
                flying|=stats[100]!=0;
                advantage=stats[101]!=0;defensive=stats[102]!=0;immune=stats[103]!=0;
                baseShield=I(stats,80);innatePierce=I(stats,92);
                if(unit==mission.dualBoss||(mission.number==68&&name=="TheTormentorID")||
                   (mission.number==83&&name=="GiantPiranhaPigID")){
                    boss=true;
                    if(mission.number==68)flying=true;
                    if(mission.number==83)baseShield=Math.Max(1,baseShield);
                    try{dual=mission.dualScript!=0?DualTurn(mission,unit,cls,stats,classes,art):new {unavailable=true};}
                    catch(InvalidDataException){dual=new {unavailable=true};}
                }
                long poolId=Pool(cls,classes);
                var pool=ReadFields(poolId);
                long special=ClassName(unit)=="CEnemyActor"?a.Ref("OverrideRoundAbilityCard"):0;
                long revealed=pool.Ref("m_RoundAbilityCard");
                long first=special!=0?special:revealed;
                var deck=Items(pool.Ref("m_AbilityCards")).Where(p=>p!=first).Take(2).ToArray();
                if(first==0&&deck.Length>0){first=deck[0];predicted=true;}
                current=Card(first,stats,art);
                if(first==0){
                    bool fixedAction=!Items(pool.Ref("m_AbilityCardsPool")).Any()&&!Items(pool.Ref("m_DiscardedAbilityCards")).Any();
                    if(fixedAction)current=Basic(c,stats);
                    reason=current!=null?"使用基础行动":fixedAction?"暂无可读牌组":"牌序未确定，等待翻牌";
                }else if(ReadFields(first).Flag("m_Shuffle"))reason="回合末洗牌，顺序未定";
                else{
                    int next=predicted?1:0;
                    if(next<deck.Length)upcoming=Card(deck[next],stats,art);
                    reason=upcoming==null?"牌库已空，等待重洗":"";
                }
            }
            int initiative=a.Flag("InitiativeLockedDuringRound")?a.Int("InitiativeLockedDuringRound",4):999;
            int secondary=999;
            object selection=player&&ClassName(cls)=="CCharacterClass"&&ClassName(unit)=="CPlayerActor"?
                ReadSelection(live,unit,cls,art,ref initiative,out secondary):null;
            string portrait=art.Portrait(name,elite);
            placed.Add(a.Ref("m_ArrayIndex"));
            rows.Add(new {id=rows.Count,hidden=hiddenTiles.Contains(a.Ref("m_ArrayIndex")),name,displayName=art.UnitTitle(name),portrait,x=a.Int("m_ArrayIndex"),y=a.Int("m_ArrayIndex",4),player,
                deckIndex=slot==4?1:slot==3?2:0,enemy=slot==1||slot==4,elite,boss,hp=a.Int("m_Health"),max=a.Int("m_MaxHealth"),
                done=a.Flag("m_PlayedThisRound"),active=a.Flag("TurnStarted"),predicted,current,upcoming,dual,reason,
                initiative,secondary,selection,conditions,positive,advantage,defensive,immune,innatePierce,standee,targetedAdv,targetedDis,
                shield=a.Flag("CachedShieldNeutralized")?0:Math.Max(baseShield,a.Int("CachedShieldValue")),healBlocked=a.Flag("CachedHealingBlocked"),ally=slot==3,
                invisible,flying=flying&&(conditions&256)==0});
        }
        try{AddObjectives(mission,scenario,visible,hiddenTiles,rows,art);}
        catch(InvalidDataException){}
        // Unrevealed rooms may only have scenario records until the door opens.
        var reserves=new[]{"Monsters","AllyMonsters","Enemy2Monsters","NeutralMonsters"};
        if(hiddenTiles.Count>0)for(int slot=0;slot<reserves.Length;slot++){
            foreach(long record in Items(live.Ref(reserves[slot]))){
                var info=Bytes(record,156);
                long location=Q(info,32);
                if(location==0||I(info,144)<=0)continue;
                var point=Bytes(location+16,8);
                long key=Q(point,0);
                if(!hiddenTiles.Contains(key)||!placed.Add(key))continue;
                string name=Text(Q(info,16));
                bool elite=name.EndsWith("EliteID");
                rows.Add(new {id=rows.Count,hidden=true,reserve=true,name,displayName=art.UnitTitle(name),portrait=art.Portrait(name,elite),
                    x=I(point,0),y=I(point,4),player=false,enemy=slot==0||slot==2,
                    elite,deckIndex=slot==2?1:0,hp=I(info,144),max=I(info,152),reason="门后预置单位，开门后确认"});
            }
        }
        if(cells.Count==0||Ptr(root+80)!=game||Ptr(root+72)!=tiles||Ptr(root+32)!=state||ReadFields(state).Int("RoundNumber")!=round)return null;
        return new {scenario=Text(live.Ref("Name")),round,mission=mission.number,rules,cells,rows,players,partySize,loot,lootCards,lootChoice,enemies=new[]{EnemyDraws(managerState,16),EnemyDraws(managerState,32),EnemyDraws(managerState,24)},images=art.common,scene,hazardDamage};
    }
}
