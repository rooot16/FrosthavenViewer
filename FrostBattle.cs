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
    long Locate(long domain=0,bool camera=false){
        string expected=camera?"CameraController":"CLootDeck";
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
                        // MonoVTable shares the domain of ScenarioState. Both classes have four virtual slots in Unity Mono.
                        if(Q(buf,j+16)!=domain||!Aligned(Q(buf,j)))continue;
                        try{
                            long klass=Q(buf,j);
                            if(Ptr(klass)!=klass||Encoding.ASCII.GetString(Bytes(Ptr(klass+72),expected.Length+1))!=expected+"\0")continue;
                            long storage=Ptr(a+j+104);
                            if(!Aligned(storage))continue;
                            if(camera){
                                if(ClassName(Ptr(storage))=="CameraController")return storage;
                            }else if(ClassName(Ptr(storage+16))=="LootCard[]")return storage;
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
        public readonly Dictionary<long,object> extraBlockers=new Dictionary<long,object>();
        public readonly HashSet<long> solidBlockers=new HashSet<long>();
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
    string ObjectiveName(Mission mission,Fields prop,Fields details,Art art){
        string title=art.ObjectTitle(Text(details.Ref("CustomLocKey")));
        if(title=="")title=art.ObjectTitle(Text(prop.Ref("PropCustomLocKey")));
        if(title!="")return title;
        string actor=Text(details.Ref("ActorClass"));
        string translated=art.UnitTitle(actor);
        if(Regex.IsMatch(translated,"[一-鿿]"))return translated;
        switch(mission.number){
            case 115:case 44:return "能量塔";
            case 65:return "元素锚点";
            case 67:return "元素核心基座";
            case 51:return "门";
        }
        return "场景目标";
    }
    void AddObjectives(Mission mission,Fields scenario,HashSet<long> visible,HashSet<long> hidden,List<object> rows,Art art){
        foreach(long unit in Items(scenario.Ref("m_Objects"))){
            var a=ReadFields(unit);
            long prop=a.Ref("m_PropAttachedTo");
            if(prop!=0&&!mission.props.ContainsKey(unit))mission.props[unit]=prop;
        }
        foreach(var pair in mission.props){
            try{AddObjective(mission,pair,visible,hidden,rows,art);}
            catch(InvalidDataException){}
        }
    }
    void AddObjective(Mission mission,KeyValuePair<long,long> pair,HashSet<long> visible,HashSet<long> hidden,List<object> rows,Art art){
        var a=ReadFields(pair.Key);
        long pos=a.Ref("m_ArrayIndex");
        if(!visible.Contains(pos)||a.Int("m_Health")<=0||a.Flag("PhasedOut")||a.Flag("Deactivated"))return;
        var prop=ReadFields(pair.Value);
        long info=prop.Ref("PropHealthDetails");
        if(info==0)return;
        var details=ReadFields(info);
        if(!details.Flag("HasHealth"))return;
        int faction=a.Int("m_Type");
        string title=ObjectiveName(mission,prop,details,art);
        bool core=mission.number==67&&(mission.elements.ContainsKey(pos)||title.Contains("核心"));
        bool tower=mission.number==115&&title=="能量塔";
        bool protect=tower||core||(mission.number==50&&title=="精神炸弹")||
            (mission.number==70&&title=="真圣橡树")||(mission.number==116&&title=="马车")||
            (mission.number==65&&title=="元素锚点")||(mission.number==30&&title=="寒冰核心");
        string image;
        if(!mission.elements.TryGetValue(pos,out image))image=core?"wild":art.ObjectImage(Text(details.Ref("ActorSpriteName")),title);
        int focus=core?1:99;
        long cls=a.Ref("m_Class");
        if(!core&&cls!=0&&ClassName(cls)=="CMonsterClass"){
            var monster=ReadFields(cls);
            if(monster.Flag("m_FocusingInitiative"))focus=monster.Int("m_FocusingInitiative",4);
        }
        rows.Add(new {id=rows.Count,objective=true,guid=Text(a.Ref("ActorGuid")),tower,name=title,displayName=title,portrait=image,
            x=a.Int("m_ArrayIndex"),y=a.Int("m_ArrayIndex",4),hidden=hidden.Contains(pos),
            player=false,enemy=!protect&&(faction==1||faction==4),
            ignoreFocus=details.Flag("IgnoredByAIFocus")||(!protect&&faction>=5),
            hp=a.Int("m_Health"),max=a.Int("m_MaxHealth"),shield=a.Flag("CachedShieldNeutralized")?0:a.Int("CachedShieldValue"),
            initiative=focus,core});
    }
    byte[] PathNodes(long finder,int size){
        if(finder==0)return null;
        try{
            long nodes=ReadFields(finder).Ref("m_Nodes");
            if(nodes!=0&&Ptr(nodes+24)==size)return Bytes(nodes+32,size*8);
        }catch(InvalidDataException){}
        return null;
    }
    // CObjectDoor.DoorIsOpen reads the pathfinder bridge at the door's tile.
    bool? DoorState(Fields tile,long node){
        if(node!=0)try{
            var n=ReadFields(node);
            if(n.Ref("Location")==tile.Ref("m_ArrayIndex")&&n.Flag("IsBridge"))
                return n.Flag("IsBridgeOpen");
        }catch(InvalidDataException){}
        foreach(long prop in Items(tile.Ref("m_Props"))){
            if(ClassName(prop)!="CObjectDoor")continue;
            var door=ReadFields(prop);
            if(!door.Flag("OnlyVisuals"))return door.Flag("m_Activated");
        }
        return null;
    }
    object[] ReadCell(Mission mission,Fields t,Room first,Room second,int standard,bool? door,Art art){
        bool water=t.Flag("TreatAsWater")||(first!=null&&first.water)||(second!=null&&second.water);
        bool ice=t.Flag("TreatAsIce")||(first!=null&&first.ice)||(second!=null&&second.ice);
        bool difficult=t.Flag("TreatAsDifficult"),hazard=t.Flag("TreatAsHazardous"),block=false,trap=false,solid=false;
        var items=new List<object>();
        if(door.HasValue){
            solid=!door.Value;
            items.Add(new {type=4,open=door.Value,los=!door.Value,high=!door.Value});
        }
        foreach(var prop in Items(t.Ref("m_Props"))){
            var h=Bytes(prop,192);
            if(h[178]!=0)continue;
            if(Q(h,136)!=0&&Q(h,128)!=0&&ClassName(Q(h,136))=="CObjectActor")
                mission.props[Q(h,136)]=prop;
            string kind=ClassName(prop);
            string title=art.ObjectTitle(Text(Q(h,104)));
            int type=I(h,172);
            if(door.HasValue&&(kind=="CObjectDoor"||type==4))continue;
            object effects=null;
            bool los=false,high=false;
            if(kind=="CObjectTrap"){
                if(h[177]!=0||Q(h,136)!=0)continue;
                type=9;trap=true;effects=TrapDetails(prop,h,standard);
            }else if(kind=="CObjectObstacle"||kind=="CObjectSnowRock"){
                if(kind=="CObjectSnowRock"&&title=="")title="雪岩";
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
            }else if(type!=4&&type!=6&&type!=7&&type!=8&&type!=13&&type!=14&&type!=19&&type!=20&&type!=22&&type!=23&&type!=28){if(title=="")continue;type=100;}
            var item=new {type,title,prefab=Text(Q(h,24)),effects,los,high};
            items.Add(item);
            if(type!=10)continue;
            // SetIsBlocker uses the anchor plus absolute TileIndex entries.
            try{
                var obstacle=ReadFields(prop);
                if(!obstacle.offsets.ContainsKey("PathingBlockers"))continue;
                foreach(long index in Items(obstacle.Ref("PathingBlockers"))){
                    var point=ReadFields(index);
                    long key=((long)point.Int("Y")<<32)|(uint)point.Int("X");
                    if(key==t.Ref("m_ArrayIndex"))continue;
                    mission.extraBlockers[key]=item;
                    if(high)mission.solidBlockers.Add(key);
                }
            }catch(InvalidDataException){}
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
        public int SampleValue(){
            a=a%55+1;b=b%55+1;
            int sample=seeds[a]-seeds[b];
            if(sample==int.MaxValue)sample--;
            if(sample<0)sample+=int.MaxValue;
            seeds[a]=sample;
            return sample;
        }
        public int Next(int count){
            return (int)(SampleValue()*(1.0/int.MaxValue)*count);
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
    string BurnName(long card,Art art){
        string title=PlayerCardTitle(card,art);
        int number;
        if(int.TryParse(title,out number)||string.IsNullOrEmpty(title)||title.Contains("_character_ability_cards_"))
            title=art.HeroCardName(ReadFields(card).Int("ID"));
        return title??"暂未读取到牌名";
    }
    // The UI consumes a roll before the player confirms. Match the logged roll
    // against the live next sample, so an older rest cannot advance it twice.
    readonly string restLog=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        @"AppData\LocalLow\Snapshot Games Inc\Frosthaven\Player.log");
    long restLogLength=-1;
    Match lastRoll;
    Match LatestRest(){
        try{
            var file=new FileInfo(restLog);
            if(!file.Exists)return null;
            if(file.Length!=restLogLength){
                using(var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(stream)){
                    long end=stream.Length;
                    stream.Position=Math.Max(0,end-65536);
                    var matches=Regex.Matches(reader.ReadToEnd(),@"\[SHORT REST ROLL\] (PerformShortRest|ShortRestChooseRedraw) actor: (\w+) [^\r\n]*?previousCardToBurnID: (\d+) [^\r\n]*?rngAfter: (\d+) \| chosen: (\d+):");
                    if(matches.Count>0)lastRoll=matches[matches.Count-1];
                    restLogLength=end;
                }
            }
            return lastRoll;
        }catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }
    string ShortRestPreview(Fields live,Fields state,Fields actor,Art art,string name,out string redraw){
        redraw=null;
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
            if(cards.Length==1)return BurnName(cards[0],art);
            var rng=CopyRandom(live.Ref("m_ScenarioRNG"));
            if(rng==null)return "随机数尚未就绪";
            var roll=LatestRest();
            int first=-1,second=-1;
            if(roll!=null&&roll.Groups[2].Value==name){
                var peek=new RandomCopy{a=rng.a,b=rng.b,seeds=(int[])rng.seeds.Clone()};
                if(peek.SampleValue().ToString()==roll.Groups[4].Value){
                    bool repeated=roll.Groups[1].Value=="ShortRestChooseRedraw";
                    string id=roll.Groups[repeated?3:5].Value;
                    first=Array.FindIndex(cards,p=>ReadFields(p).Int("ID").ToString()==id);
                    if(repeated)second=Array.FindIndex(cards,p=>ReadFields(p).Int("ID").ToString()==roll.Groups[5].Value);
                }
            }
            if(first<0)first=rng.Next(cards.Length);
            if(second<0){
                second=rng.Next(cards.Length-1);
                if(second>=first)second++;
            }
            string title=BurnName(cards[first],art);
            redraw=BurnName(cards[second],art);
            return title;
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
        string redraw;
        string shortRest=ShortRestPreview(live,state,actor,art,Text(Ptr(cls+16)),out redraw);
        return new {cards,rest,slow,locked,shortRest,redraw,confirmed=committed.Count>0};
    }
    // Inflated Mono generic classes do not store a field count at the
    // ordinary class offset. Stop as soon as both dictionary fields are found.
    void PlayerEntries(long players,out int count,out long array){
        long klass=Ptr(Ptr(players)),table=Ptr(klass+152);
        int countOffset=0,arrayOffset=0;
        for(int i=0;i<16;i++){
            var field=Bytes(table+i*32,32);
            if(Q(field,16)!=klass)break;
            string name=Encoding.ASCII.GetString(Bytes(Q(field,8),32)).Split((char)0)[0];
            if(name=="_count"||name=="count")countOffset=I(field,24);
            if(name=="_entries"||name=="entries")arrayOffset=I(field,24);
            if(countOffset>=16&&arrayOffset>=16){
                count=I(Bytes(players+countOffset,4),0);
                array=Ptr(players+arrayOffset);
                return;
            }
        }
        throw new InvalidDataException("未找到玩家统计字典字段");
    }
    // Mono Dictionary<string,CPlayerStatsScenario>: hash, next, key and value.
    // Recompute from the game's event lists so reloads and undo never double-count.
    List<object> FallenActors(Mission mission,Fields scenario,Art art){
        var result=new List<object>();
        foreach(string group in new[]{"ExhaustedPlayers","DeadObjects","DeadEnemies","DeadEnemy2Monsters","DeadHeroSummons","DeadAllyMonsters"}){
            if(!scenario.offsets.ContainsKey(group))continue;
            try{
                foreach(long unit in Items(scenario.Ref(group))){
                    var a=ReadFields(unit);
                    string guid=Text(a.Ref("ActorGuid"));
                    if(guid=="")continue;
                    bool objective=group=="DeadObjects";
                    string name="",displayName="",portrait="";
                    if(objective){
                        long handle=a.Ref("m_PropAttachedTo");
                        if(handle!=0){
                            var prop=ReadFields(handle);
                            long info=prop.Ref("PropHealthDetails");
                            if(info!=0)displayName=ObjectiveName(mission,prop,ReadFields(info),art);
                        }
                        if(displayName=="")displayName=mission.number==115?"能量塔":"场景目标";
                        portrait="propquest";
                    }else{
                        long cls=a.Ref("m_Class");
                        if(cls==0)continue;
                        name=Text(Ptr(cls+16));
                        displayName=art.UnitTitle(name);
                        portrait=art.Portrait(name,group=="ExhaustedPlayers");
                    }
                    result.Add(new {guid,name,displayName,portrait,objective,dead=true,player=group=="ExhaustedPlayers",
                        killedBy=Text(a.Ref("KilledByActorGuid")),
                        enemy=group=="DeadEnemies"||group=="DeadEnemy2Monsters"});
                }
            }catch(InvalidDataException){}
        }
        return result;
    }
    sealed class MeterEntry {
        public string name,displayName,guid;
        public bool dead;
        public int[] totals=new int[4];
        public List<object[]> events=new List<object[]>();
    }
    // Optional histories may be absent even when damage totals are available.
    void ReadHistory(Fields stats,List<object> history,string list){
        try{
            foreach(long entry in Items(stats.Ref(list))){
                var ev=ReadFields(entry);
                if(ev.Ref("ActionData")==0||ev.Ref("BaseData")==0)continue;
                var action=ReadFields(ev.Ref("ActionData"));
                var basis=ReadFields(ev.Ref("BaseData"));
                int round=basis.Int("Round"),order=basis.Int("EventOrder");
                if(list=="RemovedCondition"){
                    if(ev.Int("NegativeCondition")==2)
                        history.Add(new {round,order,wound=false,target=Text(action.Ref("MainActorGUID"))});
                }else if(list=="Modifiers"){
                    var cards=Items(ev.Ref("Modifier")).Select(Text).ToArray();
                    history.Add(new {round,order,cards,first=Text(action.Ref("MainActorClassID")),second=Text(action.Ref("SecondaryActorClassID"))});
                }else{
                    int move=action.Int("AbilityType");
                    if(move==14&&ev.Flag("HasHappened")){
                        foreach(long id in Items(ev.Ref("TargetGUIDs")))
                            history.Add(new {round,order,wound=true,source=Text(action.Ref("MainActorGUID")),target=Text(id)});
                    }
                    if(move!=34&&move!=35)continue;
                    string source=Text(action.Ref("MainActorGUID"));
                    foreach(long id in Items(ev.Ref("TargetGUIDs")))history.Add(new {round,order,move,source,target=Text(id)});
                }
            }
        }catch(InvalidDataException){}
    }
    // Attack riders are recorded on the ability event, not the later bleed tick.
    readonly List<object> woundLog=new List<object>();
    long logOwner,lastEvent;
    int logCount;
    void ReadWoundLog(Fields live,List<object> history){
        try{
            long log=live.Ref("ScenarioEventLog");
            if(log==0)return;
            long list=ReadFields(log).Ref("Events");
            if(list==0)return;
            var head=Bytes(list+16,12);
            int count=I(head,8);
            if(count<=0||count>1000000||Ptr(Q(head,0)+24)<count)return;
            long array=Q(head,0)+32;
            if(logOwner!=log||count<logCount||logCount>0&&Ptr(array+8*(logCount-1))!=lastEvent){
                logOwner=log;logCount=0;woundLog.Clear();
            }
            if(count>logCount){
                var refs=Bytes(array+8*logCount,8*(count-logCount));
                for(int i=0;i<refs.Length;i+=8){
                    lastEvent=Q(refs,i);logCount++;
                    try{
                        string name=ClassName(lastEvent);
                        if(name!="SEventAbilityCondition"&&name!="SEventAbilityAttack"&&name!="SEventActorRemovedCondition")continue;
                        var ev=ReadFields(lastEvent);
                        var a=ReadFields(ev.Ref("BaseData"));
                        int round=ev.Int("Round"),order=ev.Int("EventOrder");
                        if(name=="SEventActorRemovedCondition"){
                            if(ev.Int("NegativeCondition")==2)
                                woundLog.Add(new {round,order,wound=false,target=Text(a.Ref("MainActorGuid"))});
                            continue;
                        }
                        if(!a.Flag("HasHappened"))continue;
                        if(a.Int("AbilityType")!=14&&!Items(a.Ref("AddedNegativeConditionData")).Any(x=>ReadFields(x).Int("AddedConditionType")==14))continue;
                        string source=Text(a.Ref("MainActorGUID"));
                        foreach(long id in Items(a.Ref("TargetGUIDs")))
                            woundLog.Add(new {round,order,wound=true,source,target=Text(id)});
                    }catch(InvalidDataException){}
                }
            }
            history.AddRange(woundLog);
        }catch(InvalidDataException){}
    }
    object MeterDetail(Fields ev,long action,int metric,string from,string to,Art art){
        try{
            int cause=metric==1?0:ev.Int(metric>=3?"CauseOfDeath":"CauseOfDamage");
            int ability=0;
            string skill="";
            if(action!=0){
                var a=ReadFields(action);
                if(a.offsets.ContainsKey("AbilityType"))ability=a.Int("AbilityType");
                if(a.offsets.ContainsKey("ActingAbilityName"))skill=art.Title(Text(a.Ref("ActingAbilityName")));
                if(a.offsets.ContainsKey("CardType")&&a.Int("CardType")==1&&a.offsets.ContainsKey("CardID"))
                    skill=art.HeroCardName(a.Int("CardID"))??skill;
            }
            return new {cause,ability,skill,from,to};
        }catch(InvalidDataException){return null;}
    }
    void ReadEvents(Fields stats,MeterEntry player,Dictionary<string,MeterEntry> monsters,Art art,List<object> history){
        ReadHistory(stats,history,"Modifiers");
        ReadHistory(stats,history,"Abilities");
        ReadHistory(stats,history,"RemovedCondition");
        var lists=new[]{"DamageDealt","Heals","DamageReceived","Kills","Deaths"};
        for(int metric=0;metric<(player==null?5:4);metric++){
            foreach(long entry in Items(stats.Ref(lists[metric]))){
                var ev=ReadFields(entry);
                int amount=metric>=3?1:ev.Int(metric==1?"HealAmount":"FinalDamageAmount");
                if(amount<=0)continue;
                var row=player;
                string source="",target="",from="",to="";
                long action=ev.Ref("ActionData");
                if(action!=0){
                    var actors=ReadFields(action);
                    source=Text(actors.Ref("SecondaryActorGUID"));
                    target=Text(actors.Ref("MainActorGUID"));
                    from=Text(actors.Ref("SecondaryActorClassID"));
                    to=Text(actors.Ref("MainActorClassID"));
                }
                if(row==null){
                    bool received=metric==2||metric==4;
                    string id=received?target:source;
                    if(id.Length==0)continue;
                    if(!monsters.TryGetValue(id,out row)){
                        string name=received?to:from;
                        row=new MeterEntry{guid=id,name=name,displayName=art.UnitTitle(name)};
                        monsters.Add(id,row);
                    }
                    if(metric==4)row.dead=true;
                }
                if(metric!=4)row.totals[metric]+=amount;
                long info=ev.Ref("BaseData");
                if(info==0)continue;
                var basis=ReadFields(info);
                row.events.Add(new object[]{basis.Int("Round"),basis.Int("EventOrder"),metric,amount,source,target,art.UnitTitle(from),art.UnitTitle(to),MeterDetail(ev,action,metric,from,to,art)});
            }
        }
    }
    object ReadMonsters(Fields live,Art art,List<object> history){
        var monsters=new Dictionary<string,MeterEntry>(StringComparer.OrdinalIgnoreCase);
        try{
            long stats=live.Ref("Stats");
            if(stats==0)return null;
            long records=ReadFields(stats).Ref("m_MonsterStats");
            if(records!=0)ReadEvents(ReadFields(records),null,monsters,art,history);
            return monsters.Values.ToArray();
        }catch(InvalidDataException){return null;}
    }
    object ReadMeter(Fields live,Art art,List<object> history){
        var result=new List<object>();
        try{
            long stats=live.Ref("Stats");
            if(stats==0)return null;
            long players=ReadFields(stats).Ref("m_PlayerStats");
            if(players==0)return null;
            int count;
            long array;
            PlayerEntries(players,out count,out array);
            if(count==0)return result;
            if(count<0||count>128||array==0||Ptr(array+24)<count)return null;
            var entries=Bytes(array+32,count*24);
            for(int i=0;i<entries.Length;i+=24){
                long value=Q(entries,i+16);
                if(I(entries,i)<0||value==0)continue;
                var player=ReadFields(value);
                string name=Text(player.Ref("CharacterID"));
                if(name.Length==0)name=Text(Q(entries,i+8));
                var row=new MeterEntry{name=name,displayName=art.UnitTitle(name)};
                ReadEvents(player,row,null,art,history);
                result.Add(row);
            }
            return result;
        }catch(InvalidDataException){return null;}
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
    long cameraStorage,lastBattle;
    int battleNumber;
    static float Scalar(Fields f,string name){
        int offset;
        if(!f.offsets.TryGetValue(name,out offset))throw new InvalidDataException();
        return BitConverter.ToSingle(f.data,offset);
    }
    double? CameraAngle(long state,bool entering){
        try{
            if(entering&&cameraStorage==0){
                long domain=Ptr(Ptr(state)+16);
                cameraStorage=Aligned(domain)?Locate(domain,true):0;
            }
            if(cameraStorage!=0){
                long controller=Ptr(cameraStorage);
                if(ClassName(controller)=="CameraController"){
                    var camera=ReadFields(controller);
                    if(camera.offsets.ContainsKey("m_CameraGameHorizontalAngle")){
                        double yaw=Scalar(camera,"m_CameraGameHorizontalAngle");
                        if(Math.Abs(yaw)<=3600)return Math.Round(-yaw,2);
                    }
                }
            }
        }catch(InvalidDataException){cameraStorage=0;}
        return null;
    }
    double? StartAngle(Fields live){
        try{
            if(!live.offsets.ContainsKey("StartingCameraProfile"))return null;
            long profile=live.Ref("StartingCameraProfile");
            if(profile==0)return null;
            var start=ReadFields(profile);
            var eye=ReadFields(start.Ref("CameraPosition"));
            var focus=ReadFields(start.Ref("FocalPosition"));
            double dx=Scalar(focus,"X")-Scalar(eye,"X"),dz=Scalar(focus,"Z")-Scalar(eye,"Z");
            if(dx*dx+dz*dz>0.0001)return Math.Round(-Math.Atan2(dx,dz)*180/Math.PI,2);
        }catch(InvalidDataException){}
        return null;
    }
    public object Sample(Art art){
        if(root!=0&&!Valid(root))root=0;
        if(root==0)root=Locate();
        if(root==0||!Valid(root))return null;
        var manager=Bytes(root,96);
        long state=Q(manager,32),game=Q(manager,80),tiles=Q(manager,72);
        var live=ReadFields(state);
        bool entering=game!=lastBattle;
        if(entering){lastBattle=game;battleNumber++;}
        double? cameraAngle=CameraAngle(state,entering),startAngle=StartAngle(live);
        var scenario=ReadFields(game);
        var mission=ReadMission(live,scenario);
        List<string> rules;
        art.scenarioRules.TryGetValue(mission.number,out rules);
        int round=live.Int("RoundNumber"),size=I(manager,56)*I(manager,60);
        if(size<=0||size>1024*1024)throw new InvalidDataException();
        var refs=Bytes(tiles+32,size*8);
        var nodes=PathNodes(Q(manager,64),size);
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
            long map=t.Ref("m_HexMap"),map2=t.Ref("m_Hex2Map");
            if(map==0&&map2==0)continue;
            var door=DoorState(t,nodes==null?0:Q(nodes,i));
            // Doorways occupy edge hexes, including the border of a still hidden room.
            var first=door.HasValue?ReadRoom(map,rooms):PlayableRoom(map,t.Ref("m_Hex"),rooms);
            var second=door.HasValue?ReadRoom(map2,rooms):PlayableRoom(map2,t.Ref("m_Hex2"),rooms);
            if(first==null&&second==null)continue;
            // Shared tiles stay active while either playable side is revealed.
            bool hidden=(first==null||first.hidden)&&(second==null||second.hidden);
            if(hidden)hiddenTiles.Add(t.Ref("m_ArrayIndex"));
            else{
                if(first!=null&&first.hidden)first=null;
                if(second!=null&&second.hidden)second=null;
            }
            cells.Add(ReadCell(mission,t,first,second,standard,door,art));
            visible.Add(t.Ref("m_ArrayIndex"));
        }
        foreach(var cell in cells){
            long key=((long)(int)cell[1]<<32)|(uint)(int)cell[0];
            object blocker;
            if(!mission.extraBlockers.TryGetValue(key,out blocker))continue;
            if((int)cell[2]==1||(int)cell[2]==7)continue;
            ((List<object>)cell[3]).Add(blocker);
            cell[2]=mission.solidBlockers.Contains(key)?7:1;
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
            rows.Add(new {id=rows.Count,guid=a.offsets.ContainsKey("ActorGuid")?Text(a.Ref("ActorGuid")):"",hidden=hiddenTiles.Contains(a.Ref("m_ArrayIndex")),name,displayName=art.UnitTitle(name),portrait,x=a.Int("m_ArrayIndex"),y=a.Int("m_ArrayIndex",4),player,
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
        var history=new List<object>();
        ReadWoundLog(live,history);
        return new {history,meter=ReadMeter(live,art,history),monsterMeter=ReadMonsters(live,art,history),fallen=FallenActors(mission,scenario,art),scenario=Text(live.Ref("Name")),battleNumber,cameraAngle,startAngle,round,mission=mission.number,rules,cells,rows,players,partySize,loot,lootCards,lootChoice,enemies=new[]{EnemyDraws(managerState,16),EnemyDraws(managerState,32),EnemyDraws(managerState,24)},images=art.common,scene,hazardDamage};
    }
}
