using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Linq;

// Layout from the matching x64 Unity Mono runtime and ScenarioRuleLibrary metadata.
sealed class FrostBattle : IDisposable {
    const string Rules="6FB409F24945E0C105420D20623289E4773A17108DA2BC4F1519975604E51C4F";
    const string Mono="6CB85FC2490E13A18681334133A557210699CFA469A01F2C4088B6A2CB9F51FF";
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
    static string Hash(string p) {
        using(var f=File.OpenRead(p)) using(var h=SHA256.Create())
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-","");
    }
    public FrostBattle(Process game) {
        string file=game.MainModule.FileName;
        if(!String.Equals(Path.GetFileName(file),"Frosthaven.exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("仅支持 Frosthaven.exe");
        string dir=Path.GetDirectoryName(file);
        if(Hash(Path.Combine(dir,@"Frosthaven_Data\Managed\ScenarioRuleLibrary.dll"))!=Rules ||
           Hash(Path.Combine(dir,@"MonoBleedingEdge\EmbedRuntime\mono-2.0-bdwgc.dll"))!=Mono)
            throw new IOException("此版本的游戏规则库或 Mono 布局尚未支持。");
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
    long Locate(){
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
        if(action!=0)foreach(long ability in Items(Ptr(action+16))){
            byte[] a=Bytes(ability,856);
            int type=I(a,700);
            string kind=type>=0&&type<kinds.Length?kinds[type]:ClassName(ability).Replace("CAbility","");
            int value=I(a,824),range=I(a,832)+I(a,840),targets=I(a,844)+I(a,852);
            if(a[744]==0)value+=type==2||a[743]!=0?I(stats,68):type==1?I(stats,64):0;
            if(a[745]==0 && type==2)range+=I(stats,72);
            if(a[746]==0 && type==2)targets=I(stats,76);
            int filter=0;
            long filters=Q(a,64);
            if(filters!=0)foreach(long f in Items(Ptr(filters+16))){
                var flags=Bytes(f+392,21);
                if(flags[20]==0)filter|=I(flags,0);
            }
            var area=new List<int[]>();
            long effect=Q(a,168);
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
            bool jump=type==1&&ClassName(ability)=="CAbilityMove"&&Bytes(ability+1112,1)[0]!=0;
            int pierce=type==2&&ClassName(ability)=="CAbilityAttack"?I(Bytes(ability+1056,4),0):0;
            actions.Add(new {kind,value,pierce,range=Math.Max(0,range),targets=Math.Max(1,targets),
                mode=I(a,716),filter,area,melee,flip,jump,attached=a[820]!=0||a[822]!=0||a[742]!=0});
        }
        return new {name,initiative,shuffle,actions};
    }
    object Card(long p,byte[] stats,Art art){
        if(p==0)return null;
        var b=Bytes(p,89);
        long info=Q(b,80);
        string name=info==0?"":Text(Ptr(info+32));
        if(name=="")name=Text(Q(b,24));
        if(name=="")name="行动牌 #"+I(b,32);
        return ActionData(Q(b,72),stats,info==0?0:I(Bytes(info+44,4),0),art.Title(name),b[88]!=0);
    }
    long Pool(long cls,Dictionary<string,long> classes){
        // CardsPoolClass may not be cached yet during selection.
        for(int n=0;n<2;n++){
            long shared=Ptr(cls+168);
            if(shared!=0)return shared;
            long yml=Ptr(cls+144);
            if(yml!=0&&classes.TryGetValue(Text(Ptr(yml+64)),out shared))return shared;
            long normal=Ptr(cls+152);
            if(normal==0)return cls;
            cls=normal;
        }
        return cls;
    }
    object Basic(byte[] c,byte[] stats){
        long actions=Q(c,128);
        int level=I(c,196);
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
    object[] ReadCell(byte[] t,Room first,Room second,int standard){
        bool water=t[72]!=0||(first!=null&&first.water)||(second!=null&&second.water);
        bool ice=t[75]!=0||(first!=null&&first.ice)||(second!=null&&second.ice);
        bool difficult=t[74]!=0,hazard=t[73]!=0,block=false,trap=false,solid=false;
        var items=new List<object>();
        foreach(var prop in Items(Q(t,48))){
            var h=Bytes(prop,192);
            if(h[178]!=0)continue;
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
        return new object[]{I(t,64),I(t,68),terrain,items,(first??second).name,layers,(first??second).hidden};
    }
    // The zero delimiter separates available loot from cards already taken.
    int[] RemainingLoot(long state){
        long list=Ptr(state+344);
        if(list==0)return new int[0];
        byte[] head=Bytes(list+16,12);
        int n=I(head,8);
        if(n==0)return new int[0];
        if(n<0||n>4096||Ptr(Q(head,0)+24)<n)throw new InvalidDataException();
        return Bytes(Q(head,0)+32,n).TakeWhile(id=>id!=0).Select(id=>(int)id).ToArray();
    }
    object ReadSelection(long unit,long cls,Art art,ref int initiative,out int secondary){
        bool locked=initiative!=999;
        var state=Bytes(cls,322);
        var actor=Bytes(unit,1088);
        bool rest=state[321]!=0||actor[1050]!=0;
        bool slow=I(actor,1084)==2;
        long lead=Q(state,240),other=Q(state,248);
        var committed=Items(Q(state,120)).ToList();
        var round=Items(Q(state,128)).ToList();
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
            string raw=Text(Ptr(ptr+24));
            string title=art.Title(raw);
            if(title.Contains("_character_ability_cards_")){
                string alias=title.TrimStart('0');
                string translated=art.Title(alias);
                if(translated==alias)translated=art.Title(alias.PadLeft(alias.Length+Math.Max(0,3-alias.IndexOf('_')),'0'));
                if(!translated.Contains("_character_ability_cards_"))title=translated;
            }
            cards.Add(new {title,speed});
        }
        if(!locked){
            int bonus=state[72]!=0?I(state,76):0;
            int value=state[64]!=0?I(state,68):rest?99:primary;
            if(value!=999)initiative=value+bonus+(slow&&!rest?30:0);
        }
        return new {cards,rest,slow,locked,confirmed=committed.Count>0};
    }
    object PlayerDraws(long unit,Art art){
        long cls=Ptr(unit+672);
        if(cls==0)return null;
        var cards=new List<object>();
        foreach(long card in Items(Ptr(cls+224))){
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
        if(root==0)root=Locate();
        if(root==0||!Valid(root))return null;
        var manager=Bytes(root,96);
        long state=Q(manager,32),game=Q(manager,80),tiles=Q(manager,72);
        int round=I(Bytes(state+508,4),0),size=I(manager,56)*I(manager,60);
        if(size<=0||size>1024*1024)throw new InvalidDataException();
        var refs=Bytes(tiles+32,size*8);
        var rooms=new Dictionary<long,Room>();
        long setup=Ptr(state+448);
        string scene=Text(Ptr(state+64));
        int standard=setup==0?-1:I(Bytes(setup+108,4),0);
        int hazardDamage=setup==0?-1:I(Bytes(setup+112,4),0);
        var cells=new List<object[]>();
        var visible=new HashSet<long>();
        var hiddenTiles=new HashSet<long>();
        for(int i=0;i<refs.Length;i+=8){
            long tile=Q(refs,i);
            if(tile==0)continue;
            var t=Bytes(tile,76);
            var first=PlayableRoom(Q(t,16),Q(t,24),rooms);
            var second=PlayableRoom(Q(t,32),Q(t,40),rooms);
            if(first==null&&second==null)continue;
            // Shared tiles stay active while either playable side is revealed.
            bool hidden=(first==null||first.hidden)&&(second==null||second.hidden);
            if(hidden)hiddenTiles.Add(Q(t,64));
            else{
                if(first!=null&&first.hidden)first=null;
                if(second!=null&&second.hidden)second=null;
            }
            cells.Add(ReadCell(t,first,second,standard));
            visible.Add(Q(t,64));
        }
        var classes=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        long managerState=Ptr(state+200);
        if(managerState!=0)foreach(var entry in Items(Ptr(managerState+48))){
            long cached=Ptr(entry+40);
            if(cached!=0)classes[Text(Ptr(entry+16))]=cached;
        }
        for(int slot=152;slot<=184;slot+=8)foreach(long unit in Items(Ptr(game+slot))){
            long original=Ptr(unit+672);
            if(original!=0)classes[Text(Ptr(original+16))]=original;
        }
        classes.Remove("");
        var players=Items(Ptr(game+144)).Select(u=>PlayerDraws(u,art)).Where(p=>p!=null).ToArray();
        var loot=RemainingLoot(state);
        long party=Ptr(state+128);
        int partySize=party==0?players.Length:I(Bytes(party+24,4),0);
        var placed=new HashSet<long>();
        var rows=new List<object>();
        for(int slot=144;slot<=184;slot+=8)foreach(long unit in Items(Ptr(game+slot))){
            var a=Bytes(unit,948);
            if(a[845]!=0||a[846]!=0||!visible.Contains(Q(a,924)))continue;
            bool player=slot==144;
            long cls=Q(a,672)!=0?Q(a,672):Q(a,576);
            if(cls==0)continue;
            string name=Text(Ptr(cls+16));
            bool boss=false,elite=false,predicted=false,flying=a[819]!=0;
            string reason="无怪物牌组";
            object current=null,upcoming=null;
            int conditions=0;
            int positive=0,innatePierce=0,baseShield=0;
            bool invisible=false,advantage=false,defensive=false,immune=false;
            int standee=ClassName(unit)=="CEnemyActor"?I(Bytes(unit+1024,4),0):999;
            bool targetedAdv=false,targetedDis=false;
            if(Q(a,32)!=0){
                var target=Bytes(Q(a,32),250);
                if(Q(target,24)==unit&&target[244]!=0){
                    targetedDis=target[248]!=0;
                    targetedAdv=target[249]!=0;
                }
            }
            long tokens=Q(a,624);
            if(tokens!=0){
                foreach(long pair in Items(Ptr(tokens+32))){
                    var debuff=Bytes(pair+16,21);
                    if(debuff[20]==0)conditions|=I(debuff,0);
                }
                foreach(long pair in Items(Ptr(tokens+24)))positive|=I(Bytes(pair+24,4),0);
                invisible=(positive&1)!=0;
            }
            if(!player&&ClassName(cls)=="CMonsterClass"){
                var c=Bytes(cls,201);
                boss=c[200]!=0;elite=Q(c,152)!=0;
                var stats=Q(c,136)==0?new byte[110]:Bytes(Q(c,136),110);
                flying|=stats[100]!=0;
                advantage=stats[101]!=0;defensive=stats[102]!=0;immune=stats[103]!=0;
                baseShield=I(stats,80);innatePierce=I(stats,92);
                long pool=Pool(cls,classes);
                long special=ClassName(unit)=="CEnemyActor"?Ptr(unit+1008):0;
                long revealed=Ptr(pool+120);
                long first=special!=0?special:revealed;
                var deck=Items(Ptr(pool+104)).Where(p=>p!=first).Take(2).ToArray();
                if(first==0&&deck.Length>0){first=deck[0];predicted=true;}
                current=Card(first,stats,art);
                if(first==0){
                    bool fixedAction=!Items(Ptr(pool+88)).Any()&&!Items(Ptr(pool+112)).Any();
                    if(fixedAction)current=Basic(c,stats);
                    reason=current!=null?"使用基础行动":fixedAction?"暂无可读牌组":"等待重洗牌库";
                }else if(Bytes(first+88,1)[0]!=0)reason="回合末洗牌，顺序未定";
                else{
                    int next=predicted?1:0;
                    if(next<deck.Length)upcoming=Card(deck[next],stats,art);
                    reason=upcoming==null?"牌库已空，等待重洗":"";
                }
            }
            int initiative=a[808]!=0?I(a,812):999;
            int secondary=999;
            object selection=player&&ClassName(cls)=="CCharacterClass"&&ClassName(unit)=="CPlayerActor"?
                ReadSelection(unit,cls,art,ref initiative,out secondary):null;
            string portrait=art.Portrait(name,elite);
            placed.Add(Q(a,924));
            rows.Add(new {id=rows.Count,hidden=hiddenTiles.Contains(Q(a,924)),name,displayName=art.UnitTitle(name),portrait,x=I(a,924),y=I(a,928),player,
                deckIndex=slot==176?1:slot==168?2:0,enemy=slot==152||slot==176,elite,boss,hp=I(a,940),max=I(a,944),
                done=a[901]!=0,active=a[841]!=0,predicted,current,upcoming,reason,
                initiative,secondary,selection,conditions,positive,advantage,defensive,immune,innatePierce,standee,targetedAdv,targetedDis,
                shield=a[889]!=0?0:Math.Max(baseShield,I(a,884)),healBlocked=a[890]!=0,ally=slot==168,
                invisible,flying=flying&&(conditions&256)==0});
        }
        // Unrevealed rooms may only have scenario records until the door opens.
        if(hiddenTiles.Count>0)for(int slot=152;slot<=176;slot+=8){
            foreach(long record in Items(Ptr(state+slot))){
                var info=Bytes(record,156);
                long location=Q(info,32);
                if(location==0||I(info,144)<=0)continue;
                var point=Bytes(location+16,8);
                long key=Q(point,0);
                if(!hiddenTiles.Contains(key)||!placed.Add(key))continue;
                string name=Text(Q(info,16));
                bool elite=name.EndsWith("EliteID");
                rows.Add(new {id=rows.Count,hidden=true,reserve=true,name,displayName=art.UnitTitle(name),portrait=art.Portrait(name,elite),
                    x=I(point,0),y=I(point,4),player=false,enemy=slot==152||slot==168,
                    elite,deckIndex=slot==168?1:0,hp=I(info,144),max=I(info,152),reason="门后预置单位，开门后确认"});
            }
        }
        if(cells.Count==0||Ptr(root+80)!=game||Ptr(root+72)!=tiles||Ptr(root+32)!=state||I(Bytes(state+508,4),0)!=round)return null;
        return new {scenario=Text(Ptr(state+16)),round,cells,rows,players,partySize,loot,enemies=new[]{EnemyDraws(managerState,16),EnemyDraws(managerState,32),EnemyDraws(managerState,24)},images=art.common,scene,hazardDamage};
    }
}
