using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QingTing {
// A retained vector scene. Only transforms and opacity change between frames.
internal sealed class Journey {
    readonly List<Action<double>> motion=new List<Action<double>>();
    readonly Dictionary<string,Brush> palette=new Dictionary<string,Brush>();
    readonly Canvas stage;
    const string Ink="#123E42",Gold="#FFB94C",Ivory="#FFF4CF",Jade="#11987F";
    Brush Paint(string color){
        Brush brush;
        if(!palette.TryGetValue(color,out brush)){
            brush=(Brush)new BrushConverter().ConvertFromString(color);
            brush.Freeze();palette[color]=brush;
        }
        return brush;
    }
    static T Add<T>(Canvas parent,T item,double x,double y) where T:UIElement {
        Canvas.SetLeft(item,x);Canvas.SetTop(item,y);parent.Children.Add(item);return item;
    }
    Canvas Group(Canvas parent,double x=0,double y=0,double scale=1){
        var c=Add(parent,new Canvas(),x,y);
        if(scale!=1)c.RenderTransform=new ScaleTransform(scale,scale);
        return c;
    }
    void Rect(Canvas c,double x,double y,double w,double h,string color,double radius=0){
        Add(c,new Rectangle{Width=w,Height=h,RadiusX=radius,RadiusY=radius,Fill=Paint(color)},x,y);
    }
    Ellipse Disc(Canvas c,double x,double y,double r,string color){
        return Add(c,new Ellipse{Width=2*r,Height=2*r,Fill=Paint(color)},x-r,y-r);
    }
    void Shape(Canvas c,string data,string color,double width=0){
        var p=new Path{Data=Geometry.Parse(data)};
        if(width==0)p.Fill=Paint(color);
        else{p.Stroke=Paint(color);p.StrokeThickness=width;p.StrokeStartLineCap=p.StrokeEndLineCap=PenLineCap.Round;}
        Add(c,p,0,0);
    }
    void Loop(double period,double speed,Action<Canvas> draw){
        var strip=Group(stage);
        for(int i=0;i<=Math.Ceiling(540/period);i++)draw(Group(strip,i*period));
        var shift=new TranslateTransform();strip.RenderTransform=shift;
        motion.Add(t=>shift.X=-(t*speed%period));
    }
    void Pine(Canvas parent,double x,double y,double size,string color){
        var c=Group(parent,x,y,size);
        Shape(c,"M0,-44 L-8,-27 H-4 L-12,-15 H-7 L-16,-3 H-2 V1 H2 V-3 H16 L7,-15 H12 L4,-27 H8 Z",color);
        Shape(c,"M0,-44 L8,-27 H4 L12,-15 H7 L16,-3 H0Z","#190F4546");
    }
    void Cloud(Canvas parent,double x,double y,double scale){
        var c=Group(parent,x,y,scale);
        Shape(c,"M0,0 Q1,-6 12,-6 C13,-18 27,-21 34,-14 C40,-32 65,-28 65,-11 Q81,-15 85,-4 Q95,-5 99,0Z","#CEFFFEF2");
        Rect(c,28,4,50,2,"#A8FFFBE4",1);
        Rect(c,83,4,9,2,"#A8FFFBE4",1);
    }
    void Wheel(Canvas car,double x,double r){
        var y=44-r;
        Disc(car,x,y,r,Ink);Disc(car,x,y,r-2.2,"#447172");Disc(car,x,y,r-3.3,Ink);
        var spokes=Group(car,x,y);
        var spin=new RotateTransform();spokes.RenderTransform=spin;
        for(int i=0;i<3;i++){
            var line=Group(spokes);line.RenderTransform=new RotateTransform(i*60);
            Rect(line,-r+2.7,-.7,2*r-5.4,1.4,"#81A29B",.7);
        }
        motion.Add(t=>spin.Angle=(t*65/r*180/Math.PI)%360);
        Disc(car,x,y,2.1,Gold);
    }
    void Car(Canvas c,double x){
        var body=Group(c,x,0);
        Rect(body,2,5,78,30,Ink,5);
        Rect(body,4,6,74,26,Ivory,3);
        Rect(body,4,22,74,10,Jade);
        Rect(body,4,22,74,2,Gold);
        Rect(body,4,29,74,3,"#04745F");
        Rect(body,0,2,82,6,Ink,3);
        Rect(body,4,2,74,1.8,"#36746A",1);
        for(int i=0;i<5;i++){
            var window=Group(body,9+13.3*i,10);
            Rect(window,0,0,10.5,10,Ink,2);Rect(window,1,1,8.5,8,"#FFCF71",1);
            Shape(window,"M1,8 V1 H9 Z","#FFFFDA");
        }
        Rect(body,36,26,10,1.5,"#FFDE8C",.75);
        Wheel(body,16,6.9);Wheel(body,66,6.9);
    }
    void Train(){
        var train=Group(stage,133,106);
        var ride=new TranslateTransform();train.RenderTransform=ride;
        motion.Add(t=>{ride.X=7*Math.Sin(.6*t);ride.Y=.52*Math.Sin(8*t);});
        Rect(train,8,32,241,4,Ink,2);
        Car(train,0);Car(train,87);
        var engine=Group(train,175);
        Rect(engine,1,1,33,33,Ink,3);
        Rect(engine,3,2,29,28,Jade,2);
        Rect(engine,6,5,23,14,Ivory,2);
        Rect(engine,8,7,19,10,Ink,1);
        Rect(engine,9,7,7,9,Gold,1);Rect(engine,18,7,8,9,Gold,1);
        Shape(engine,"M9,7 H16 L9,15Z M18,7 H26 L18,15Z",Ivory);
        Rect(engine,-2,-3,39,6,Ink,3);
        Rect(engine,0,-4,35,2.5,"#D45736",1);
        Rect(engine,31,10,51,23,Ink,9);
        Rect(engine,32,12,43,16,"#086B61",6);
        Rect(engine,34,13,40,6,"#27AB8B",3);
        Rect(engine,40,4,12,9,Ink,4);Rect(engine,41,5,10,6,Gold,3);
        Rect(engine,38,10,3,21,Gold);Rect(engine,65,10,3,21,Gold);
        Shape(engine,"M58,12 L56,0 L53,-5 H69 L66,0 L65,12Z",Ink);
        Rect(engine,52,-7,18,5,"#DD5E39",1.5);
        Rect(engine,55,0,12,2,Gold);
        Rect(engine,75,11,6,19,Ink,3);
        Disc(engine,80,18,5,Gold);Disc(engine,81,18,3,"#FFFBD7");
        Shape(engine,"M84,15 L114,6 V29 L84,21Z","#42FFF7B6");
        Rect(engine,0,29,85,6,"#CA4E32",2);Rect(engine,1,28,83,2,Gold,1);
        Shape(engine,"M80,32 H86 L94,43 H78 Z",Ink);
        Shape(engine,"M81,34 L83,41 M85,34 L89,41",Gold,1.4);
        Wheel(engine,13,10);Wheel(engine,37,10);Wheel(engine,57,7);Wheel(engine,72,7);
        var rod=Group(engine,13,34);
        var crank=new TranslateTransform();rod.RenderTransform=crank;
        Rect(rod,-1,-1.1,26,2.2,"#FFD077",1);
        motion.Add(t=>{crank.X=3*Math.Cos(6.5*t);crank.Y=3*Math.Sin(6.5*t);});
        for(int i=0;i<10;i++){
            int k=i;
            var puff=Group(engine,61,-9);
            if(k%3==0){
                Shape(puff,"M-4,4 V-6 L5,-8 V2 M-4,-3 L5,-5","#166B63",1.9);
                Disc(puff,-6,4,2.8,"#166B63");Disc(puff,3,2,2.8,"#166B63");
            }else{
                Disc(puff,0,0,7,"#FFFEF1");Disc(puff,-5,1,4.5,"#FFFEF1");Disc(puff,5,2,4,"#FFFEF1");
            }
            var m=new MatrixTransform();puff.RenderTransform=m;
            motion.Add(t=>{
                double f=(t/3.5+k*.1)%1;
                var a=Matrix.Identity;
                double s=k%3==0?.6+f*.7:.45+f*1.75;
                a.Scale(s,s);a.Rotate(Math.Sin(8*f+k)*12);
                a.Translate(-126*f*f-13*f,-69*Math.Sqrt(f)+Math.Sin(11*f+k)*3);
                m.Matrix=a;puff.Opacity=Math.Min(1,Math.Min(f*14,3*(1-f)));
            });
        }
    }
    public Journey(Canvas scene){
        stage=scene;
        var sky=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(118,211,211),0));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(255,239,187),.59));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(251,184,116),1));
        scene.Background=sky;
        Disc(scene,413,62,55,"#2CFFF8BF");Disc(scene,413,62,43,"#63FFF8C3");
        Disc(scene,413,62,32,"#FFF8D5");Disc(scene,413,62,29,"#FFCA69");
        Loop(540,4,c=>{Cloud(c,22,44,.83);Cloud(c,145,28,.48);Cloud(c,310,67,.66);Cloud(c,456,55,.75);});
        var birds=Group(scene,168,39);
        Shape(birds,"M0,3 Q4,-1 9,5 Q12,-2 18,0 M25,-7 Q28,-10 32,-6 Q36,-11 39,-9 M29,7 Q33,5 36,10 Q40,4 44,6","#386E69",1.45);
        var flight=new TranslateTransform();birds.RenderTransform=flight;
        motion.Add(t=>{flight.Y=3*Math.Sin(t);flight.X=22*Math.Sin(t*.21);});
        Loop(540,7,c=>{
            Shape(c,"M0,102 L49,82 L71,84 L133,53 L153,64 L176,60 L240,95 L302,88 L334,77 L349,80 L381,68 L404,84 L422,80 L475,56 L518,89 L540,102 V150 H0Z","#90C5B4");
            Shape(c,"M98,71 L133,53 L153,64 L176,60 L204,75 L175,69 L160,73 L136,64 L122,70 L125,64 Z M448,68 L475,56 L501,76 L478,67 L471,71 L465,65Z","#FFF3D3");
            Shape(c,"M0,88 Q35,89 69,72 L136,102 L187,88 L218,100 L276,111 Q338,77 372,91 L395,96 L451,81 L503,99 L540,88 V150 H0Z","#66AB9D");
            Shape(c,"M0,121 Q52,96 121,101 T218,116 L363,105 L436,116 L540,105 V167 H0Z","#ADDFCE");
            Rect(c,109,116,62,2,Ivory,1);Rect(c,410,123,51,1.4,Ivory);Rect(c,350,130,83,2,Ivory);
        });
        Loop(540,16,c=>{
            Shape(c,"M0,100 Q45,83 104,111 T245,134 Q337,118 373,138 L435,126 Q499,101 540,100 V200 H0Z","#409687");
            for(int i=0;i<48;i++){
                double x=11*i,y=119-19*Math.Cos(x*Math.PI/270);
                Pine(c,x,y,.22+.17*Math.Pow(Math.Cos(i*3.7),2),"#409687");
            }
            Shape(c,"M0,132 Q60,117 116,141 Q218,181 318,149 Q427,115 540,132 V202 H0Z","#23796D");
            for(int i=0;i<23;i++)Pine(c,23.3*i,144+11*Math.Sin(.28*i),.46+.35*Math.Sin(i*8),"#23796D");
        });
        Rect(scene,0,150,540,48,"#75BEB0");
        Loop(90,65,c=>{
            Shape(c,"M0,154 H90 V204 H82 V198 C82,155 8,155 8,198 V204 H0Z","#194C4C");
            Shape(c,"M0,157 H90 V201 H87 V195 C87,151 3,151 3,195 V201 H0Z","#397666");
            Rect(c,0,150,90,3,Ink);Rect(c,0,153,90,2,"#EBB86C");Rect(c,0,155,90,4,"#235051");
            for(int i=0;i<6;i++)Rect(c,15*i,154,3,2,"#9D7853");
        });
        Train();
        Loop(540,84,c=>{
            Shape(c,"M0,178 Q37,165 81,186 T222,200 Q302,196 367,200 Q435,196 540,178 V208 H0Z","#134D49");
            Pine(c,22,190,1.34,"#155954");Pine(c,61,195,.9,"#165E50");Pine(c,481,199,1.25,"#12574B");
            Pine(c,451,199,.87,"#134D49");Pine(c,226,216,.73,"#16564E");
            for(int i=0;i<8;i++)Disc(c,i*13,186+1.5*i,9+i*.45,i%2==0?"#197461":"#196458");
            for(int i=0;i<13;i++)Disc(c,7+i*6,184+1.05*i+Math.Sin(i*4)*3,1.6,i%2==0?Gold:Ivory);
        });
        Frame(0);
    }
    public void Frame(double seconds){foreach(var change in motion)change(seconds);}
}
}
