using System;
using System.IO;
using System.Net;
using System.Text;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

sealed class Art {
    readonly string data,dir;
    readonly Dictionary<string,string> keys=new Dictionary<string,string>();
    readonly Dictionary<string,Texture> index=new Dictionary<string,Texture>();
    readonly Dictionary<string,string> saved=new Dictionary<string,string>();
    public readonly List<string> common=new List<string>();
    public Art(string game,string target){
        data=Path.Combine(game,"Frosthaven_Data");dir=target;
        using(var reader=new StreamReader(typeof(Art).Assembly.GetManifestResourceStream("art.idx"))){
            string line;
            while((line=reader.ReadLine())!=null){
                int split=line.IndexOf(' ');
                keys[line.Substring(split+1)]=line.Substring(0,split);
            }
        }
        foreach(string name in new[]{"resources.assets","misc_characterportraits","misc_gui","misc_globalsettings","misc_shareddependencies"}){
            try{
                bool plain=name=="resources.assets";
                string file=plain?Path.Combine(data,name):Path.Combine(data,@"StreamingAssets\AssetBundles\Base",name);
                using(var source=new Assets(file,plain))IndexTextures(source);
            }catch(Exception e){Console.WriteLine("跳过无法读取的素材包 "+name+" "+e.Message);}
        }
        foreach(var entry in index){
            string key=entry.Key;
            int width=entry.Value.width;
            if(key.StartsWith("hint")||key.StartsWith("prop")||key.StartsWith("tile")||key.StartsWith("ground")||
               width==132||width==128||key=="face"||key=="title"||key=="init"||key=="border"||key=="gold")
                if(Load(key)!=null)common.Add(key);
        }
        try{LoadTitles();}catch(IOException){Console.WriteLine("本地译名暂不可用。");}
        catch(UnauthorizedAccessException){Console.WriteLine("无法访问本地译名。");}
    }
    sealed class Texture {
        public Assets source;
        public long start;
        public int width,height,format;
    }
    // UnityFS reports uncompressed object addresses. Keep its block directory for lazy portrait reads.
    sealed class Assets:IDisposable {
        public readonly string file;
        public readonly bool plain;
        public long streamStart;
        BinaryReader reader;
        long[] starts,positions;
        int[] sizes;
        int cached=-1;
        byte[] block;
        static int Big(byte[] b,int i){return IPAddress.NetworkToHostOrder(BitConverter.ToInt32(b,i));}
        static long Long(byte[] b,int i){return IPAddress.NetworkToHostOrder(BitConverter.ToInt64(b,i));}
        static BinaryReader Open(string path){
            return new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
        }
        public Assets(string path,bool raw){
            plain=raw;file=path;
            if(!raw)using(var f=Open(file)){
                byte[] header=f.ReadBytes(64);
                if(Encoding.ASCII.GetString(header,0,7)!="UnityFS")throw new InvalidDataException();
                int p=12;
                for(int i=0;i<2;i++)p=Array.IndexOf(header,(byte)0,p)+1;
                int packed=Big(header,p+8),length=Big(header,p+12),flags=Big(header,p+16);
                if(packed<1||packed>16777216||length<20||length>16777216)throw new InvalidDataException();
                f.BaseStream.Position=(p+35)&~15;
                byte[] table=f.ReadBytes(packed);
                if((flags&63)!=0)table=Unpack(table,length);
                int count=Big(table,16);
                if(count<1||count>(table.Length-20)/10)throw new InvalidDataException();
                starts=new long[count];positions=new long[count];sizes=new int[count];
                long address=0,disk=f.BaseStream.Position;
                if((flags&512)!=0)disk=(disk+15)&~15L;
                for(int i=0;i<count;i++){
                    int at=20+i*10;
                    int size=Big(table,at),compressed=Big(table,at+4);
                    if(size<=0||size>131072||compressed<=0||compressed>262144)throw new InvalidDataException();
                    starts[i]=address;positions[i]=disk;
                    sizes[i]=(table[at+9]&63)==0?-compressed:compressed;
                    address+=size;disk+=compressed;
                }
                p=20+count*10;
                int nodes=Big(table,p);p+=4;
                for(int i=0;i<nodes;i++){
                    int end=Array.IndexOf(table,(byte)0,p+20);
                    if(Encoding.ASCII.GetString(table,p+20,end-p-20).EndsWith(".resS"))streamStart=Long(table,p);
                    p=end+1;
                }
            }
            reader=Open(file);
        }
        public void Dispose(){reader.Dispose();reader=null;block=null;cached=-1;}
        public byte[] Pixels(long start,int length){
            using(var f=Open(plain?file+".resS":file))return Read(f,start,length);
        }
        public byte[] Read(long pos,int length){return Read(reader,pos,length);}
        byte[] Read(BinaryReader f,long pos,int length){
            if(plain){
                f.BaseStream.Position=pos;
                var bytes=f.ReadBytes(length);
                if(bytes.Length!=length)throw new EndOfStreamException();
                return bytes;
            }
            var output=new byte[length];
            int i=Array.BinarySearch(starts,pos);
            if(i<0)i=~i-1;
            for(int written=0;written<length;i++){
                if(i<0||i>=starts.Length)throw new InvalidDataException();
                if(cached!=i){
                    f.BaseStream.Position=positions[i];
                    byte[] raw=f.ReadBytes(Math.Abs(sizes[i]));
                    block=sizes[i]>0?Unpack(raw,131072):raw;cached=i;
                }
                int skip=checked((int)(pos-starts[i]));
                int take=Math.Min(length-written,block.Length-skip);
                if(take<=0)throw new InvalidDataException();
                Buffer.BlockCopy(block,skip,output,written,take);
                pos+=take;written+=take;
            }
            return output;
        }
    }
    void IndexTextures(Assets source){
        long offset=IPAddress.NetworkToHostOrder(BitConverter.ToInt64(source.Read(0,48),32));
        if(offset<64||offset>67108864)throw new InvalidDataException();
        byte[] meta=source.Read(0,(int)offset);
        int p=Array.IndexOf(meta,(byte)0,48)+5;
        bool tree=meta[p++]!=0;
        int count=BitConverter.ToInt32(meta,p);p+=4;
        if(count<1||count>meta.Length/23)throw new InvalidDataException();
        int[] types=new int[count];
        for(int i=0;i<count;i++){
            int type=types[i]=BitConverter.ToInt32(meta,p);
            p+=23+(type==114?16:0);
            if(tree){
                p+=8+32*BitConverter.ToInt32(meta,p)+BitConverter.ToInt32(meta,p+4);
                p+=4+4*BitConverter.ToInt32(meta,p);
            }
        }
        int objects=BitConverter.ToInt32(meta,p);p=(p+7)&~3;
        for(int j=0;j<objects;j++,p+=24){
            if(types[BitConverter.ToInt32(meta,p+20)]!=28)continue;
            long address=offset+BitConverter.ToInt64(meta,p+8);
            byte[] b=source.Read(address,Math.Min(384,BitConverter.ToInt32(meta,p+16)));
            int n=BitConverter.ToInt32(b,0),at=(n+7)&~3;
            string key;
            if(n<=0||n>256||at+108>b.Length||!keys.TryGetValue(Encoding.UTF8.GetString(b,4,n),out key)||index.ContainsKey(key))continue;
            int w=BitConverter.ToInt32(b,at+8),h=BitConverter.ToInt32(b,at+12),fmt=BitConverter.ToInt32(b,at+24);
            if(w<=0||h<=0||w>8192||h>8192||(fmt!=10&&fmt!=12&&fmt!=4))continue;
            int inline=BitConverter.ToInt32(b,at+92);
            long start=inline>0?address+at+96:source.streamStart+BitConverter.ToInt64(b,at+96);
            int size=inline>0?inline:BitConverter.ToInt32(b,at+104);
            if(start<0||size<TextureSize(w,h,fmt))continue;
            if(source.plain){
                if(inline!=0||at+133>b.Length||Encoding.ASCII.GetString(b,at+112,21)!="resources.assets.resS")continue;
                while(w>=512&&h>=512&&size>=TextureSize(w,h,fmt)*5/4){
                    int level=TextureSize(w,h,fmt);
                    start+=level;size-=level;w/=2;h/=2;
                }
            }
            index[key]=new Texture{source=source,start=start,width=w,height=h,format=fmt};
        }
    }
    readonly Dictionary<string,string> titles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    // Localisation entries contain a key, two metadata strings and a language list.
    // Search aligned keys in overlapping blocks so asset reordering needs no new index.
    static readonly Regex titleKey=new Regex(@"^(?:(Monsters Ability Cards/Monster_Ability_|Heroes Ability Cards/)|ENV/|ScenarioGuide/|Scenarios/|Default GH Legacy/|NPCs/|Heroes/|Summons/)[a-zA-Z0-9_ -]+$");
    static readonly Dictionary<string,string> ruleSymbols=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
        {"Attack","攻击"},{"Damage","伤害"},{"Move","移动"},{"Range","射程"},{"Heal","治疗"},{"Wound","流血"},
        {"Stun","眩晕"},{"Flying","飞行"},{"Shield","护盾"},{"Target","目标"},{"Push","推"},{"Pull","拉"},
        {"Muddle","混乱"},{"Curse","诅咒"},{"Retaliate","反击"},{"Disarm","缴械"},{"Poison","中毒"},
        {"Disadvantage","劣势"},{"Advantage","优势"},{"Brittle","脆弱"},{"Pierce","穿透"},{"Gold","金币"},
        {"LostIcon","烧牌"},{"Immobilize","定身"},{"Jump","跳跃"},{"Regenerate","再生"},{"Invisible","隐身"},
        {"Bane","厄运"},{"Teleport","传送"},{"Allies","盟友"},{"Enemy","敌人"},{"IceHex","冰面"},
        {"Earth","土"},{"Air","风"},{"Fire","火"},{"Ice","冰"},{"Light","光"},{"Dark","暗"}
    };
    static string RuleSymbol(Match match){
        string name=match.Groups[1].Value.Trim('"'),prefix="",label;
        if(name.StartsWith("Create")){prefix="灌注";name=name.Substring(6);}
        else if(name.StartsWith("Consume")){prefix="消耗";name=name.Substring(7);}
        return prefix+(ruleSymbols.TryGetValue(name,out label)?label:name);
    }
    void LoadTitles(){
        const int block=4*1024*1024,overlap=16384;
        byte[] bytes=new byte[block+overlap];
        using(var stream=new FileStream(Path.Combine(data,"resources.assets"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
            int keep=0;
            while(true){
                int count=keep+stream.Read(bytes,keep,bytes.Length-keep);
                for(int i=0;i<block&&i+8<=count;i+=4){
                    byte c=bytes[i+4];
                    if(c!='E'&&c!='M'&&c!='H'&&c!='D'&&c!='N'&&c!='S')continue;
                    int n=BitConverter.ToInt32(bytes,i);
                    if(n<7||n>260||i+4+n>count)continue;
                    string key=System.Text.Encoding.ASCII.GetString(bytes,i+4,n);
                    if(!titleKey.IsMatch(key))continue;
                    bool env=key.StartsWith("ENV/");
                    int pos=((i+4+n+3)&~3)+(env?8:12);
                    for(int field=env?-1:0;field<=10&&pos+4<=count;field++){
                        int len=BitConverter.ToInt32(bytes,pos);
                        if(len<0||len>1024||pos+4+len>count)break;
                        if(field==10){
                            string text=System.Text.Encoding.UTF8.GetString(bytes,pos+4,len);
                            if(!Regex.IsMatch(text,"[一-鿿]"))break;
                            string id=key.Substring(key.LastIndexOf('/')+1);
                            if(env)titles[id]=text;
                            else if(key.StartsWith("Scenarios/")||key.StartsWith("ScenarioGuide/")){
                                if(Regex.IsMatch(id,@"_SCENARIO_OBJECT_\d+$",RegexOptions.IgnoreCase)){
                                    titles[id]=Regex.Replace(text,@"\{\d+\}[个份]?|^个(?=雪堆)|<[^>]+>","").Trim();
                                    titles[ObjectKey(id)]=titles[id];
                                }
                                var match=Regex.Match(id,@"^FH_(?:Scenario_Campaign_|SG_)?0*([1-9][0-9]*)_(?:SCENARIO_(?:OBJECTIVE|MODIFIER)_\d+|.+_D)$",RegexOptions.IgnoreCase);
                                if(match.Success){
                                    int number=int.Parse(match.Groups[1].Value);
                                    List<string> rules;
                                    if(!scenarioRules.TryGetValue(number,out rules))scenarioRules[number]=rules=new List<string>();
                                    text=Regex.Replace(text,@"<sprite name=([^>]+)>",RuleSymbol,RegexOptions.IgnoreCase);
                                    text=Regex.Replace(text,@"<[^>]+>","");
                                    text=Regex.Replace(text,@"\{[^}]+\}","（数值见游戏）");
                                    if(!rules.Contains(text))rules.Add(text);
                                }
                            }else if(key.StartsWith("Monsters Ability Cards/")||key.StartsWith("Heroes Ability Cards/")){
                                if(key.StartsWith("Monsters"))titles[id]=text;
                                else if(id.EndsWith("_1")||(id.Contains("_character_ability_cards_")&&!Regex.IsMatch(id,@"_\d+[a-z]*$"))){
                                    titles[id]=text;
                                    int split=id.IndexOf('_'),number;
                                    if(split>0&&int.TryParse(id.Substring(0,split),out number))
                                        titles["heroCard/"+number]=text;
                                }
                            }else{
                                id=Regex.Replace(id,"^FS_Character_","");
                                if(Regex.IsMatch(id,"^[a-zA-Z0-9]{2,60}$")&&text.Length<=24&&!text.Contains("{"))
                                    titles["unit/"+id]=text;
                            }
                        }
                        pos=(pos+len+7)&~3;
                    }
                }
                if(count<=block)break;
                keep=count-block;
                Buffer.BlockCopy(bytes,block,bytes,0,keep);
            }
        }
    }
    public readonly Dictionary<int,List<string>> scenarioRules=new Dictionary<int,List<string>>();
    public string HeroCardName(int id){
        string name;
        return titles.TryGetValue("heroCard/"+id,out name)?name:null;
    }
    public string Title(string raw){
        string id=raw.Substring(raw.LastIndexOf('/')+1),result;
        if(titles.TryGetValue(id,out result))return result;
        if(!id.StartsWith("Monster_Ability_"))return id;
        string shortName=Regex.Replace(id,"^Monster_Ability_[0-9]+_[^_]+_","");
        return Regex.Replace(shortName.Replace('_',' '),"([a-z])([A-Z])","$1 $2");
    }
    static string ObjectKey(string id){
        return Regex.Replace(id,@"_Campaign_0+(?=\d)","_Campaign_",RegexOptions.IgnoreCase);
    }
    public string ObjectTitle(string key){
        if(String.IsNullOrWhiteSpace(key))return "";
        string id=key.Substring(key.LastIndexOf('/')+1),title;
        if(ObjectKey(id)=="FH_Scenario_Campaign_115_SCENARIO_OBJECT_1")return "能量塔";
        if(titles.TryGetValue(ObjectKey(id),out title)&&Regex.IsMatch(title,"[一-鿿]"))return title;
        return Regex.IsMatch(id,"[一-鿿]")?id:"";
    }
    public string ObjectImage(string sprite,string title){
        string icon;
        if(!String.IsNullOrEmpty(sprite)&&keys.TryGetValue(sprite,out icon)&&Load(icon)!=null)return icon;
        if(title.Contains("门"))return "propdoor";
        if(title=="马车")return Load("pwagon")??"propquest";
        if(title=="巨大的柱子")return Load("phulkingpillar")??"propquest";
        return "propquest";
    }
    public string UnitTitle(string name){
        string id=Regex.Replace(name.ToLowerInvariant(),"[^a-z0-9]","");
        id=Regex.Replace(id,"(elite)?id$","");
        string title;
        if(titles.TryGetValue("unit/"+id,out title))return title;
        id=Regex.Replace(id,"s[0-9]+$","");
        if(titles.TryGetValue("unit/"+id,out title))return title;
        if(id=="reinforcement")return "援军";
        return Regex.Replace(name,"(Elite)?ID$","");
    }
    // Class IDs and the shipped texture names use different spellings and word order.
    static readonly Dictionary<string,string> portraitAliases=new Dictionary<string,string>{
        {"lightningeel","lightingeel"},{"lightningeelsea","lightingeel"},
        {"artificer","artificier"},{"harbingerofshadow","harbingershadow"},
        {"helpervillager","helpervilliger"},{"hobblinghound","hobbledhound"},
        {"caravanwagon","wagon"},{"craintallengyr","crain"},{"denpanghelper","denpang"},
        {"thebluebrother","brothersblue"},{"theredbrother","brothersred"},
        {"thepowercore","powercore"},{"therender","render"},{"theinfuser","infuser"},
        {"vestigeoftheimprisonedgod","vestigeofimprisonedgod"},{"scabwit","vermlingscabwid"},
        {"repairbot","hiverepairdrone"},{"zuspawn","zuswarm"},{"grundel","gurndel"},
        {"villager01","helpervilliger"},{"villager02","helpervilliger"},{"villager","helpervilliger"},
        {"cityguardarcher","cityarcher"},{"cityguardswordofjustice","flamingswordofjustice"},
        {"thecoralcorpse","coralcorpse"},{"themaw","hungrymaw"},{"theorphanally","theorphan"},
        {"fishkingally","fishking"},{"theshimmermirrored","theshimmer"},{"mirrorentity","mirroredentity"},
        {"mirroredcharacter111simplified","mirroredentity"},{"algoxsnowspeakerorange","algoxsnowspeaker"},
        {"blacksmith","theblacksmith"},{"harrower","harrowerinfester"}
    };
    public string Portrait(string name,bool elite){
        string id=Regex.Replace(name.ToLowerInvariant(),"[^a-z0-9]","");
        id=Regex.Replace(id,"id$","");
        // Scenario suffixes can precede or follow the elite marker.
        id=Regex.Replace(id,"elite[0-9]+$","elite");
        id=Regex.Replace(id,"s[0-9]+$","");
        if(id.EndsWith("elite")){elite=true;id=id.Substring(0,id.Length-5);}
        id=Regex.Replace(id,"s[0-9]+$","");
        string alias;
        if(portraitAliases.TryGetValue(id,out alias))id=alias;
        id=Regex.Replace(id,"^algox(archer|guard|priest|scout)snowspeaker$","algox$1");
        id=Regex.Replace(id,"^fracturedlieutenant(clawcrusher|mindsnipper|wavethrower)(dark|light|earth|ice|air|fire)$","lurker$1");
        if(id=="dummyhealthdoor")return Load("propdoor")??Load("punknown");
        string exact=(elite?Load("p"+id+"elite"):null)??Load("p"+id);
        if(exact!=null)return exact;
        // Only try owner-prefixed summons. A generic suffix can match an unrelated boss.
        string match=null;
        foreach(var pair in keys){
            if(!pair.Key.StartsWith("FH_UI_SUMMONS_")||!pair.Value.EndsWith(id))continue;
            if(match!=null)return Load("punknown");
            match=pair.Value;
        }
        return Load(match??"punknown");
    }
    string Load(string key){
        Texture texture;
        string found;
        if(saved.TryGetValue(key,out found))return found;
        if(!index.TryGetValue(key,out texture))return null;
        try{
            int w=texture.width,h=texture.height,fmt=texture.format;
            byte[] pixels=texture.source.Pixels(texture.start,TextureSize(w,h,fmt));
            Decode(pixels,w,h,fmt,Path.Combine(dir,key+".png"));
            return saved[key]=key;
        }catch(Exception e){
            Console.WriteLine("素材不可用 "+key+" "+e.Message);
            return saved[key]=null;
        }
    }
    static int Length(byte[] input,ref int i,int count){
        if(count==15){int b;do{b=input[i++];count+=b;}while(b==255);}
        return count;
    }
    static byte[] Unpack(byte[] input,int capacity){
        // UnityFS LZ4 blocks. Matches can overlap their own output.
        byte[] dest=new byte[capacity];
        int i=0,n=0;
        while(i<input.Length){
            int token=input[i++];
            int count=Length(input,ref i,token>>4);
            Buffer.BlockCopy(input,i,dest,n,count);i+=count;n+=count;
            if(i==input.Length)break;
            int dist=input[i]+256*input[i+1];i+=2;
            if(dist==0||dist>n)throw new InvalidDataException();
            int match=Length(input,ref i,token&15)+4;
            while(match-->0){dest[n]=dest[n-dist];n++;}
        }
        if(n!=dest.Length)Array.Resize(ref dest,n);
        return dest;
    }
    static int Rgb(int c){
        return ((c>>11)*255/31<<16)|(((c>>5)&63)*255/63<<8)|(c&31)*255/31;
    }
    static int Mix(int a,int b,int k){
        int v=0;
        for(int shift=0;shift<24;shift+=8)
            v|=((((a>>shift)&255)*k+((b>>shift)&255))/ (k+1))<<shift;
        return v;
    }
    static int TextureSize(int w,int h,int fmt){
        return fmt==4?w*h*4:w*h/(fmt==10?2:1);
    }
    static void Decode(byte[] data,int w,int h,int fmt,string file){
        // DXT1 / DXT5 blocks are stored from the bottom row up.
        var colors=new int[4];var alpha=new int[8];var image=new int[w*h];
        int p=0;
        if(fmt==4){
            // Uncompressed RGBA32, used by the Hulking Pillar portrait.
            for(int y=h-1;y>=0;y--)for(int x=0;x<w;x++,p+=4)
                image[y*w+x]=(data[p+3]<<24)|(data[p]<<16)|(data[p+1]<<8)|data[p+2];
        }else for(int y=0;y<h;y+=4)for(int x=0;x<w;x+=4){
            ulong mask=0;
            if(fmt==12){
                alpha[0]=data[p];alpha[1]=data[p+1];
                int steps=alpha[0]>alpha[1]?7:5;
                alpha[6]=0;alpha[7]=255;
                for(int i=1;i<steps;i++)alpha[i+1]=((steps-i)*alpha[0]+i*alpha[1])/steps;
                mask=BitConverter.ToUInt64(data,p)>>16;p+=8;
            }
            int a=BitConverter.ToUInt16(data,p),b=BitConverter.ToUInt16(data,p+2);
            bool clear=fmt==10&&a<=b;
            colors[0]=Rgb(a);colors[1]=Rgb(b);
            colors[2]=Mix(colors[0],colors[1],clear?1:2);colors[3]=Mix(colors[1],colors[0],2);
            uint select=BitConverter.ToUInt32(data,p+4);p+=8;
            for(int j=0;j<16;j++){
                int c=(int)(select&3),opacity=fmt==12?alpha[mask&7]:clear&&c==3?0:255;
                image[(h-1-y-j/4)*w+x+j%4]=colors[c]|(opacity<<24);
                select>>=2;mask>>=3;
            }
        }
        using(var bitmap=new Bitmap(w,h,PixelFormat.Format32bppArgb)){
            var locked=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bitmap.PixelFormat);
            Marshal.Copy(image,0,locked.Scan0,image.Length);
            bitmap.UnlockBits(locked);
            if(w>600){
                using(var small=new Bitmap(bitmap,w/3,h/3))small.Save(file,ImageFormat.Png);
            }else bitmap.Save(file,ImageFormat.Png);
        }
    }
}
