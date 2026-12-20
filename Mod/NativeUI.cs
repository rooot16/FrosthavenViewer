using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using ScenarioRuleLibrary;
using UImage=UnityEngine.UI.Image;

// All coordinates are in canvas pixels, relative to the lower left of the parent.
public sealed partial class Viewer {
    RectTransform hud,plate,list,hoverRoot,deckRoot;
    readonly Dictionary<string,Sprite> artCache=new Dictionary<string,Sprite>();
    readonly Dictionary<string,Tuple<string,bool>> portraitKeys=new Dictionary<string,Tuple<string,bool>>();
    readonly Dictionary<string,Sprite> portraits=new Dictionary<string,Sprite>();
    readonly List<Texture2D> textures=new List<Texture2D>();
    readonly Dictionary<Rect,Action> clicks=new Dictionary<Rect,Action>();
    readonly Color gold=new Color(1,.84f,.5f), pale=new Color(.91f,.92f,.87f);
    readonly Color ink=new Color(.06f,.09f,.11f,.96f);
    RectTransform RectUI(Transform parent,string label,float x,float y,float w,float h){
        var t=(RectTransform)new GameObject(label,typeof(RectTransform)).transform;
        t.SetParent(parent,false);Place(t,x,y,w,h);return t;
    }
    static void Place(RectTransform t,float x,float y,float w,float h){
        t.anchorMin=t.anchorMax=t.pivot=Vector2.zero;
        t.sizeDelta=new Vector2(w,h);t.anchoredPosition=new Vector2(x,y);
    }
    static void Empty(Transform parent){
        for(int i=parent.childCount-1;i>=0;i--){
            var go=parent.GetChild(i).gameObject;
            go.SetActive(false);Destroy(go);
        }
    }
    Sprite Asset(string key){
        if(art==null||string.IsNullOrEmpty(key))return null;
        if(artCache.TryGetValue(key,out var sprite))return sprite;
        string file=Path.Combine(Paths.CachePath,"FHViewer",key+".png");
        if(!File.Exists(file))return artCache[key]=null;
        var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
        if(!ImageConversion.LoadImage(tex,File.ReadAllBytes(file),true)){Destroy(tex);return null;}
        textures.Add(tex);
        return artCache[key]=Sprite.Create(tex,new Rect(0,0,tex.width,tex.height),Vector2.one*.5f,100,0,SpriteMeshType.FullRect);
    }
    void FreeArt(){
        foreach(var s in artCache.Values)if(s)Destroy(s);
        foreach(var t in textures)if(t)Destroy(t);
    }
    UImage Image(Transform p,float x,float y,float w,float h,Color tint,Sprite sprite=null){
        var img=RectUI(p,"Image",x,y,w,h).gameObject.AddComponent<UImage>();
        img.sprite=sprite;img.color=tint;img.raycastTarget=false;
        return img;
    }
    Text Label(Transform p,string value,float x,float y,float width,float h,int size=15,TextAnchor align=TextAnchor.MiddleLeft,Color? color=null){
        var t=RectUI(p,"Text",x,y,width,h).gameObject.AddComponent<Text>();
        t.font=font;t.fontSize=size;t.color=color??pale;t.alignment=align;t.raycastTarget=false;
        t.supportRichText=false;t.resizeTextForBestFit=true;t.resizeTextMinSize=10;t.resizeTextMaxSize=size;
        t.text=value;return t;
    }
    void Icon(Transform p,string key,float x,float y,float size,string fallback){
        if(key=="strengthen")key="strenghten";
        var sprite=Asset(key);
        if(sprite)Image(p,x,y,size,size,Color.white,sprite).preserveAspect=true;
        else Label(p,fallback,x,y,size,size,14,TextAnchor.MiddleCenter,gold);
    }
    void Portrait(Transform parent,string id,float x,float y,float size){
        if(!portraits.TryGetValue(id,out var sprite)||!sprite){
            if(art!=null&&portraitKeys.TryGetValue(id,out var p))
                sprite=Asset(art.Portrait(p.Item1,p.Item2));
        }
        if(sprite)Image(parent,x,y,size,size,Color.white,sprite).preserveAspect=true;
        else if(id=="")Icon(parent,"hinttrap",x,y,size,"◇");
        else Label(parent,string.IsNullOrEmpty(Who(id))?"◇":Who(id).Substring(0,1),x,y,size,size,14,TextAnchor.MiddleCenter,gold);
    }
    void InitUI(){
        var go=new GameObject("FHViewer",typeof(RectTransform),typeof(Canvas),typeof(GraphicRaycaster));
        go.transform.SetParent(transform,false);hud=(RectTransform)go.transform;
        var canvas=go.GetComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=31000;

        hoverRoot=RectUI(hud,"Monster cards",0,0,0,0);
        deckRoot=RectUI(hud,"Modifier cards",0,0,0,0);
        plate=RectUI(hud,"Battle meter",0,0,0,0);
        invalidate=true;
        Log.LogInfo("Native HUD ready");
    }
    bool dragging,invalidate=true,overMeter;
    int horizontal,vertical;
    Rect startBox;
    Vector2 startPoint,display;
    CameraController locked,zoomCamera;
    readonly object zoomSource=new object();
    bool zoomBlocked;
    void BlockZoom(bool block){
        if(block==zoomBlocked&&(!block||zoomCamera))return;
        if(block&&!zoomCamera)zoomCamera=FindObjectOfType<CameraController>();
        if(zoomCamera)zoomCamera.DisableCameraInput(block?CameraController.ECameraInput.Zoom:CameraController.ECameraInput.None,zoomSource);
        zoomBlocked=block;
    }
    float offset,limit;
    Art renderedArt;
    void ReleaseDrag(){
        dragging=false;
        var c=locked;locked=null;
        if(c)try{c.DisableCameraInput(false,this);}catch(Exception ex){Fail(ex);}
    }
    void BeginDrag(Vector2 pt){
        startPoint=pt;startBox=chart;dragging=true;
        locked=FindObjectOfType<CameraController>();
        if(locked)locked.DisableCameraInput(true,this);
    }
    float Height=>collapsed?36:chart.height;
    void MeterUpdate(){
        bool show=ready||logs.Count>0;
        plate.gameObject.SetActive(show);
        if(!show){BlockZoom(false);overMeter=false;if(dragging)ReleaseDrag();return;}
        if(display.x!=Screen.width||display.y!=Screen.height||renderedArt!=art){
            display=new Vector2(Screen.width,Screen.height);renderedArt=art;invalidate=true;
        }
        var mouse=Mouse.current;
        if(mouse==null||!Application.isFocused){overMeter=false;BlockZoom(false);if(dragging)ReleaseDrag();}
        if(mouse!=null&&Application.isFocused){
            var pt=mouse.position.ReadValue();
            var local=pt-chart.position;
            overMeter=new Rect(chart.x,chart.y,chart.width,Height).Contains(pt);
            BlockZoom(overMeter);
            if(!dragging&&overMeter&&mouse.leftButton.wasPressedThisFrame){
                horizontal=local.x<12?-1:local.x>chart.width-12?1:0;
                vertical=local.y<12?-1:local.y>Height-12?1:0;
                if(!collapsed&&horizontal!=0&&vertical!=0)BeginDrag(pt);
                else if(local.y>Height-36&&local.x>38&&local.x<chart.width-12){
                    horizontal=vertical=0;BeginDrag(pt);
                }else{
                    foreach(var hitbox in clicks)if(hitbox.Key.Contains(local)){hitbox.Value();invalidate=true;break;}
                }
            }
            if(dragging){
                if(!mouse.leftButton.isPressed)ReleaseDrag();
                else{
                    Vector2 d=pt-startPoint;
                    if(horizontal==0)chart.position=startBox.position+d;
                    else{
                        if(horizontal<0)chart.xMin=Mathf.Clamp(startBox.xMin+d.x,0,startBox.xMax-338);
                        else chart.xMax=Mathf.Clamp(startBox.xMax+d.x,startBox.xMin+338,Screen.width);
                        if(vertical<0)chart.yMin=Mathf.Clamp(startBox.yMin+d.y,0,startBox.yMax-195);
                        else chart.yMax=Mathf.Clamp(startBox.yMax+d.y,startBox.yMin+195,Screen.height);
                        invalidate=true;
                    }
                }
            }
            if(overMeter&&!collapsed&&mouse.scroll.y.ReadValue()!=0){
                offset=Mathf.Clamp(offset-48*Mathf.Sign(mouse.scroll.y.ReadValue()),0,limit);
                invalidate=true;
            }
        }
        chart.width=Mathf.Min(chart.width,Screen.width);chart.height=Mathf.Min(chart.height,Screen.height);
        chart.x=Mathf.Clamp(chart.x,0,Screen.width-chart.width);
        chart.y=Mathf.Clamp(chart.y,0,Screen.height-Height);
        Place(plate,chart.x,chart.y,chart.width,Height);
        if(invalidate){invalidate=false;DrawMeter();}
    }
    void Button(string title,float x,float y,float w,float h,Action click,bool on=false){
        clicks[new Rect(x,y,w,h)]=click;
        if(on)Image(plate,x,y,w,2,gold);
        Label(plate,title,x,y,w,h,14,TextAnchor.MiddleCenter,on?gold:pale);
    }
    void DrawMeter(){
        Empty(plate);clicks.Clear();
        float w=chart.width,h=Height;
        Image(plate,0,0,w,h,ink).raycastTarget=true;
        if(Asset("face"))Image(plate,0,0,w,h,new Color(1,1,1,.55f),Asset("face"));
        Image(plate,0,h-36,w,36,Color.white,Asset("title")).color=new Color(.66f,.62f,.54f,.88f);
        if(Asset("border"))Image(plate,0,0,w,h,new Color(1,1,1,.72f),Asset("border"));
        Button(collapsed?"▶":"▼",6,h-35,32,32,()=>{collapsed=!collapsed;});
        Label(plate,"战斗统计    第 "+round+" 轮",42,h-35,w-125,33,16,TextAnchor.MiddleLeft,gold);
        if(collapsed)return;
        {
            string[] tabs={"伤害","治疗","承伤","击杀","友军伤害"};
            string[] icons={"attack","heal","shield","wound","damage"};
            float unit=(w-22)/5.4f;
            for(int i=0;i<5;i++){
                int j=i;float x=10+i*unit;
                Icon(plate,icons[i],x,h-62,16,"◇");
                Button(tabs[i],x+16,h-69,(i==4?1.4f:1)*unit-16,30,()=>{metric=j;offset=0;detail=null;},metric==i);
            }
            Button((npcs?"◆ ":"◇ ")+"NPC数据",8,h-99,89,28,()=>{npcs=!npcs;offset=0;},npcs);
            Button((indirect?"◆ ":"◇ ")+"间接数据",98,h-99,91,28,()=>{indirect=!indirect;offset=0;},indirect);
            Label(plate,"总计       每回合",w-146,h-99,130,28,13,TextAnchor.MiddleRight);
        }
        float top=h-104,height=top-12;
        list=RectUI(plate,"Records",9,12,w-18,height);
        list.gameObject.AddComponent<RectMask2D>();
        var rows=MeterRows();
        limit=Mathf.Max(0,rows.Sum(x=>x.height)-height);
        offset=Mathf.Min(offset,limit);
        float y=height+offset;
        Line pinned=null;
        foreach(var row in rows){
            y-=row.height;
            if(row.pin&&y>height-row.height){pinned=row;continue;}
            if(y+row.height>0&&y<height)DrawLine(row,y,w-18,height);
        }
        if(pinned!=null){
            float start=12+height-pinned.height;
            foreach(var key in clicks.Keys.Where(r=>r.yMin<12+height&&r.yMax>start).ToArray())clicks.Remove(key);
            DrawLine(pinned,height-pinned.height,w-18,height);
        }
        if(limit>0)Image(plate,w-7,12+(height-28)*(1-offset/limit),2,28,gold);
        foreach(float x in new[]{2f,w-12})foreach(float z in new[]{2f,h-4})Image(plate,x,z,10,2,gold);
    }
    sealed class Line {
        public float height=30;
        public bool pin;
        public Action click;
        public Action<float,float> paint;
    }
    void DrawLine(Line row,float y,float width,float height){
        row.paint(y,width);
        if(row.click==null)return;
        float low=Mathf.Max(0,y),high=Mathf.Min(y+row.height,height);
        clicks[new Rect(9,12+low,width,high-low)]=row.click;
    }
    Line Description(string text,int h=34,Action click=null)=>new Line{
        height=h,click=click,paint=(y,w)=>Label(list,text,7,y,w-14,h,15)
    };
    List<Line> MeterRows(){
        var result=new List<Line>();
        string Owner(Entry x)=>metric==2?x.to:x.from;
        var groups=logs.Where(x=>(!x.indirect||indirect)&&(metric==2?(x.kind==0||x.kind==4)&&x.from!=x.to:x.kind==metric))
            .GroupBy(Owner).Where(g=>heroes.Contains(g.Key)||npcs||g.Key=="").OrderByDescending(g=>g.Sum(x=>x.value)).ToArray();
        int peak=groups.Length==0?1:groups[0].Sum(x=>x.value),rank=0;
        foreach(var g in groups){
            int amount=g.Sum(x=>x.value),number=++rank;
            string key=g.Key;
            bool open=key==expanded;
            result.Add(new Line{pin=open,height=34,click=()=>{
                expanded=open?null:key;detail=null;
                if(!open){var actor=actors.Find(a=>Id(a)==key);if(ready&&actor!=null){Select(actor);expandFocus=actor;}}
            },paint=(y,w)=>{
                Image(list,0,y,w,34,new Color(.09f,.13f,.14f));
                Image(list,0,y+1,w*amount/peak,32,dead.Contains(key)?new Color(.28f,.29f,.29f):heroes.Contains(key)?new Color(.17f,.37f,.37f):new Color(.4f,.19f,.18f));
                if(open)Image(list,0,y+1,2,32,gold);
                Label(list,number.ToString(),4,y,21,34,13);
                Portrait(list,key,26,y+2,30);
                Label(list,Who(key),62,y,w-188,34);
                Label(list,amount.ToString(),w-125,y,47,34,16,TextAnchor.MiddleRight,gold);
                Label(list,(amount/(float)Math.Max(1,round)).ToString("0.0"),w-75,y,69,34,14,TextAnchor.MiddleRight);
            }});
            if(!open)continue;
            foreach(var x in g.Reverse()){
                string id=x.order+"/"+x.from+"/"+x.to+"/"+x.kind;
                result.Add(new Line{height=32,click=()=>detail=detail==id?null:id,paint=(y,w)=>{
                    Label(list,"回合"+x.round,2,y,50,32,13);
                    float col=(w-123)/2;
                    Portrait(list,x.from,54,y+4,24);
                    Label(list,Who(x.from),81,y,col-29,32,14);
                    Label(list,"→",54+col,y,19,32,17,TextAnchor.MiddleCenter,gold);
                    Portrait(list,x.to,75+col,y+4,24);
                    Label(list,Who(x.to),102+col,y,col-29,32,14);
                    Label(list,metric==3?"击杀":x.value.ToString(),w-46,y,42,32,16,TextAnchor.MiddleRight,gold);
                }});
                if(detail==id)result.Add(Description(x.method+(x.mods==""?"":"\n"+x.mods),48));
            }
        }
        if(result.Count==0)result.Add(Description("暂无记录"));
        return result;
    }
}
