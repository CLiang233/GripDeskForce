using System;
using System.IO;
using System.Reflection;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
class Model {
 const int N=1728;
 double h; double[] bias,mu,sd,alpha,z;
 public byte[] anchor;
 public int id;
 public static double[] Read(BinaryReader r,int n){var a=new double[n];for(int i=0;i<n;i++)a[i]=r.ReadDouble();return a;}
 public Model(int i){id=i;using(var r=new BinaryReader(File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ForceData","vision"+i+".bin")))){
 h=r.ReadDouble();bias=Read(r,3);mu=Read(r,N);sd=Read(r,N);alpha=Read(r,2400);z=Read(r,800*N);anchor=r.ReadBytes(640*480);if(anchor.Length!=307200)throw new IOException();}}
 public double[] Resize(byte[] src){
 int w=id==1?640:540,H=id==1?480:395,off=id==1?0:16050;
 var line=new float[48];var res=new double[N];
 for(int j=0;j<36;j++){
 for(int y=j*H/36;y<((j+1)*H+35)/36;y++){
 float wy=(float)(Math.Min((j+1)*H,(y+1)*36)-Math.Max(j*H,y*36))/H;
 for(int i=0;i<48;i++){
 float v=0;
 for(int x=i*w/48;x<((i+1)*w+47)/48;x++){
 float wx=(float)(Math.Min((i+1)*w,(x+1)*48)-Math.Max(i*w,x*48))/w;
 v+=wx*src[off+640*y+x];}
 line[i]+=wy*v;}}
 for(int i=0;i<48;i++){res[j*48+i]=line[i];line[i]=0;}}
 return res;}
 public double[] Predict(double[] x,bool guard){
 var f=(double[])bias.Clone();double norm=0,peak=0;
 for(int i=0;i<N;i++){if(guard && sd[i]<1 && Math.Abs(x[i]-mu[i])>0.3*sd[i])x[i]=mu[i];x[i]=(x[i]-mu[i])/sd[i];norm+=x[i]*x[i];}
 if(guard&&norm>100)return null;
 for(int r=0;r<800;r++){double g=0;int b=r*N;
 for(int i=0;i<N;i++){double d=x[i]-z[b+i];g+=d*d;}
 double a=Math.Exp(-g/(2*h*h));peak=Math.Max(peak,a);for(int k=0;k<3;k++)f[k]+=a*alpha[r*3+k];}
 return guard && peak<0.00001 ? null : f;}
}
class Overlay{
 public static Model[] models;
 PictureBox box; Image last; bool busy; int gen,manual; Model model; double[] f,zero; long stamp; string state="等待画面"; bool hidden;
 static Stopwatch clock=Stopwatch.StartNew();
 public Overlay(PictureBox b){box=b;b.Paint+=Paint;b.MouseUp+=Menu;}
 public static byte[] Gray(Bitmap im){
 var a=new byte[307200];
 using(var b=im.Clone(new Rectangle(0,0,640,480),PixelFormat.Format24bppRgb)){
 var data=b.LockBits(new Rectangle(0,0,640,480),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
 try{byte[] row=new byte[1920];for(int y=0;y<480;y++){
 Marshal.Copy(IntPtr.Add(data.Scan0,data.Stride*y),row,0,1920);
 for(int i=0;i<640;i++)a[y*640+i]=(byte)((row[3*i]*1868+row[3*i+1]*9617+row[3*i+2]*4899+8192)>>14);}}
 finally{b.UnlockBits(data);}}
 return a;}
 public static int Identify(byte[] a){
 double best=0;int n=0;
 foreach(Model m in models){double sx=0,sy=0,xx=0,yy=0,xy=0;int k=0;
 for(int i=0;i<a.Length;i+=13){double x=a[i],y=m.anchor[i];sx+=x;sy+=y;xx+=x*x;yy+=y*y;xy+=x*y;k++;}
 double score=(xy-sx*sy/k)/Math.Sqrt((xx-sx*sx/k)*(yy-sy*sy/k));
 if(score>0.55&&score>best){n=m.id;best=score;}}
 return n;}
 bool collecting;
 List<double[]> samples=new List<double[]>();
 void Clear(string why){zero=f=null;collecting=false;samples.Clear();state=why;}
 void Begin(){gen++;Clear("保持空载，正在采样");collecting=true;stamp=clock.ElapsedMilliseconds;box.Invalidate();}
 void Accept(double[] val){
 stamp=clock.ElapsedMilliseconds;
 if(val==null||Array.Exists(val,v=>double.IsNaN(v)||double.IsInfinity(v))){Clear("图像异常，请检查后重新清零");return;}
 if(zero==null){
 if(!collecting){state="请空载，右键选择空载清零";return;}
 samples.Add(val);if(samples.Count>24)samples.RemoveAt(0);
 state="保持空载 "+samples.Count+"/24";
 if(samples.Count<24)return;
 double[] b=new double[3];
 for(int j=0;j<3;j++){
 double[] a=samples.ConvertAll(v=>v[j]).ToArray();Array.Sort(a);
 if(a[21]-a[2]>(j==2?0.6:0.10)){state="读数不稳，保持空载";return;}
 b[j]=(a[11]+a[12])/2;}
 zero=b;collecting=false;samples.Clear();}
 f=val;}
 void Reset(){Clear("等待新画面");gen++;last=null;zero=f=null;model=null;state="等待新画面";box.Invalidate();}
 public async void Update(){
 if(box.IsDisposed||busy)return;
 if(!box.Visible||box.Image==null){if(last!=null)Reset();return;}
 if((collecting||zero!=null)&&clock.ElapsedMilliseconds-stamp>950){Clear("画面暂停，请重新清零");box.Invalidate();}if(last==box.Image)return;
 last=box.Image;var im=last as Bitmap;int ticket=gen;busy=true;
 try{
 if(im==null||im.Width!=640||im.Height!=480){Clear("需要 640×480 原图");return;}
 var data=Gray(im);int n=manual==0?Identify(data):manual;
 if(n==0){Clear("未识别传感器");return;}
 var m=models[n-1];if(model!=m){model=m;Clear("请空载清零");}
 var val=await Task.Run(()=>m.Predict(m.Resize(data),true));
 if(gen==ticket){Accept(val);}}
 catch(Exception){Clear("图像读取失败");}
 finally{busy=false;if(!box.IsDisposed)box.Invalidate();}}
 void Menu(object sender,MouseEventArgs e){
 if(e.Button!=MouseButtons.Right)return;
 var c=new ContextMenuStrip();
 c.Items.Add("空载清零（24帧）",null,(o,a)=>Begin()).Enabled=model!=null;
 c.Items.Add("清除基线并停止显示",null,(o,a)=>Reset());
 c.Items.Add(hidden?"显示测力":"隐藏测力",null,(o,a)=>{hidden=!hidden;box.Invalidate();});
 for(int i=0;i<=2;i++){int n=i;c.Items.Add((i==manual?"✓  ":"    ")+(i==0?"自动匹配":"固定传感器 "+i),null,(o,a)=>{manual=n;Reset();});}
 c.Closed+=(o,a)=>c.Dispose();c.Show(box,e.Location);}
 void Paint(object sender,PaintEventArgs e){
 if(hidden||box.Image==null)return;
 var g=e.Graphics;var save=g.Save();float scale=Math.Min(box.ClientSize.Width/640f,box.ClientSize.Height/480f);if(scale<=0)return;
 g.TranslateTransform((box.ClientSize.Width-640*scale)/2,(box.ClientSize.Height-480*scale)/2);g.ScaleTransform(scale,scale);
 g.SmoothingMode=SmoothingMode.AntiAlias;
 using(var bg=new SolidBrush(Color.FromArgb(222,8,25,41)))
 using(var font=new Font("Microsoft YaHei UI",17,FontStyle.Bold,GraphicsUnit.Pixel))
 using(var pen=new Pen(Color.Cyan,5))
 using(var cap=new AdjustableArrowCap(4,5)){
 g.FillRectangle(bg,0,0,640,36);
 if(f==null)g.DrawString((model==null?"TacTip":"S"+model.id)+"  ·  "+state+"   |   右键设置",font,Brushes.White,10,5);
 else{
 double x=f[0],y=f[1],z=f[2];if(zero!=null){x-=zero[0];y-=zero[1];z-=zero[2];}
 double t=Math.Sqrt(x*x+y*y),mag=Math.Sqrt(t*t+z*z);
 string title=string.Format(CultureInfo.InvariantCulture,"S{0}  {1}   Fx {2:+0.000;-0.000;0.000}   Fy {3:+0.000;-0.000;0.000}   Fz {4:+0.000;-0.000;0.000} N     右键设置",model.id,"相对",x,y,z);
 g.DrawString(title,font,Brushes.White,10,5);
 g.FillRectangle(bg,0,441,640,39);
 g.DrawString(string.Format(CultureInfo.InvariantCulture,"|F| {0:F3} N    XY {1:F3} N    +X →  +Y ↑    Fz 低可信",mag,t),font,Brushes.White,10,448);
 g.FillEllipse(bg,309,229,22,22);g.FillEllipse(Brushes.Cyan,315,235,10,10);
 if(t>=.01){
 float l=(float)Math.Min(164,22+330*t);
 float u=320+l*(float)(x/t),v=240-l*(float)(y/t);
 pen.CustomEndCap=cap;
 using(var outline=new Pen(Color.FromArgb(180,0,12,30),8)){outline.CustomEndCap=cap;g.DrawLine(outline,320,240,u,v);}
 g.DrawLine(pen,320,240,u,v);}
 }}
 g.Restore(save);}
}
class Start {
 static System.Windows.Forms.Timer timer;
 static List<Overlay> views=new List<Overlay>();
 static Form desk;
 static PictureBox Get(Form form,string name){return (PictureBox)form.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance).GetValue(form);}
 static void Pulse(object sender,EventArgs e){
 try{
 if(desk==null||desk.IsDisposed){
 views.Clear();desk=null;
 foreach(Form w in Application.OpenForms)if(w.GetType().FullName=="GripDesk.Desk"){desk=w;break;}
 if(desk==null)return;
 var a=Get(desk,"picA");var b=Get(desk,"picB");if(a==null||b==null){desk=null;return;}
 views.Add(new Overlay(a));views.Add(new Overlay(b));
 desk.Text+="  ·  TacTip V3.1 · ZeroFix";
 }
 foreach(var o in views)o.Update();
 }catch(Exception ex){timer.Stop();MessageBox.Show("测力层未启动 "+ex.Message);}
 }
 [STAThread] static void Main(string[] args){
 try{
 Overlay.models=new[]{new Model(1),new Model(2)};
 
 string path=AppDomain.CurrentDomain.BaseDirectory;Directory.SetCurrentDirectory(path);
 var asm=Assembly.LoadFrom(Path.Combine(path,"GripDesk.exe"));
 timer=new System.Windows.Forms.Timer();timer.Interval=65;timer.Tick+=Pulse;timer.Start();
 asm.EntryPoint.Invoke(null,new object[]{args});
 }catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"GripDeskForce");}}
}



