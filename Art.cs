using System;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// Index entries describe this build's texture streams, never contain game pixels.
sealed class Art {
    readonly string data,dir;
    readonly Dictionary<string,string[]> index=new Dictionary<string,string[]>();
    readonly Dictionary<string,string> saved=new Dictionary<string,string>();
    public readonly List<string> common=new List<string>();
    public Art(string game,string target){
        data=Path.Combine(game,"Frosthaven_Data");dir=target;
        try{LoadTitles();}catch(IOException){Console.WriteLine("本地译名暂不可用。");}
        using(var reader=new StreamReader(typeof(Art).Assembly.GetManifestResourceStream("art.idx"))){
            string line;
            while((line=reader.ReadLine())!=null){
                string[] v=line.Split(' ');
                index.Add(v[0],v);
                if(v[0].StartsWith("hint")||v[0].StartsWith("prop")||v[1]=="tex"||v[3]=="132"||v[3]=="128"||v[0]=="face"||v[0]=="title"||v[0]=="init"||v[0]=="border"||v[0]=="gold")
                    if(Load(v[0])!=null)common.Add(v[0]);
            }
        }
    }
    readonly Dictionary<string,string> titles=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    void LoadTitles(){
        string file=Path.Combine(data,"resources.assets");
        if(!File.Exists(file)||new FileInfo(file).Length!=597951524)return;
        using(var indexReader=new StreamReader(typeof(Art).Assembly.GetManifestResourceStream("names.idx")))
        using(var reader=new BinaryReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))){
            string line;
            while((line=indexReader.ReadLine())!=null){
                int split=line.IndexOf(' ');
                reader.BaseStream.Position=int.Parse(line.Substring(0,split));
                int length=reader.ReadInt32();
                if(length>0&&length<=1024)titles[line.Substring(split+1)]=System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
            }
        }
    }
    public string Title(string raw){
        string id=raw.Substring(raw.LastIndexOf('/')+1),result;
        if(titles.TryGetValue(id,out result))return result;
        if(!id.StartsWith("Monster_Ability_"))return id;
        string shortName=Regex.Replace(id,"^Monster_Ability_[0-9]+_[^_]+_","");
        return Regex.Replace(shortName.Replace('_',' '),"([a-z])([A-Z])","$1 $2");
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
    public string Portrait(string name,bool elite){
        string id="p"+Regex.Replace(name.ToLowerInvariant(),"[^a-z0-9]","");
        if(id.EndsWith("id"))id=id.Substring(0,id.Length-2);
        if(id.EndsWith("elite")){elite=true;id=id.Substring(0,id.Length-5);}
        string exact=(elite?Load(id+"elite"):null)??Load(id);
        if(exact!=null)return exact;
        // Scenario variants and summons can omit the owner prefix in the class ID.
        id=Regex.Replace(id,@"s[0-9]+$","");
        if(id.Length<5)return null;
        if(index.ContainsKey(id))return Load(id);
        string match=null;
        foreach(string k in index.Keys){
            if(!k.StartsWith("p")||!k.EndsWith(id.Substring(1)))continue;
            if(match!=null)return null;
            match=k;
        }
        return match==null?null:Load(match);
    }
    string Load(string key){
        string[] v;
        string found;
        if(saved.TryGetValue(key,out found))return found;
        if(!index.TryGetValue(key,out v))return null;
        try{
            int w=int.Parse(v[3]),h=int.Parse(v[4]),fmt=int.Parse(v[5]);
            string file=v[1]=="tex"?Path.Combine(data,"resources.assets.resS"):
                Path.Combine(data,@"StreamingAssets\AssetBundles\Base",v[1]);
            using(var f=new BinaryReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))){
                if(f.BaseStream.Length!=long.Parse(v[2]))return saved[key]=null;
                f.BaseStream.Position=long.Parse(v[6]);
                int size=w*h/(fmt==10?2:1);
                byte[] pixels=new byte[size];
                if(v.Length==7)pixels=f.ReadBytes(size);
                else{
                    int skip=int.Parse(v[7]),pos=0;
                    for(int i=8;i<v.Length;i++){
                        int len=int.Parse(v[i]);
                        byte[] block=f.ReadBytes(Math.Abs(len));
                        if(len>0)block=Unpack(block);
                        int take=Math.Min(size-pos,block.Length-skip);
                        Buffer.BlockCopy(block,skip,pixels,pos,take);
                        pos+=take;skip=0;
                    }
                    if(pos!=size)throw new InvalidDataException();
                }
                Decode(pixels,w,h,fmt,Path.Combine(dir,key+".png"));
            }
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
    static byte[] Unpack(byte[] input){
        // UnityFS LZ4 blocks. Matches can overlap their own output.
        byte[] dest=new byte[131072];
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
    static void Decode(byte[] data,int w,int h,int fmt,string file){
        // DXT1 / DXT5 blocks are stored from the bottom row up.
        var colors=new int[4];var alpha=new int[8];var image=new int[w*h];
        int p=0;
        for(int y=0;y<h;y+=4)for(int x=0;x<w;x+=4){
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
