using System;
using System.IO;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
class TestTool{
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr OpenDesktop(string n,uint flags,bool inherit,uint access);
 [DllImport("user32.dll",SetLastError=true)] static extern bool SetThreadDesktop(IntPtr h);
 static int Arg(string[] args,string key,int fallback){
  int i=Array.IndexOf(args,"--window-"+key);return i<0?fallback:int.Parse(args[i+1]);
 }
 static void Display(string work,string[] args){
  var desktop=Environment.GetEnvironmentVariable("STUDIO_DESKTOP");
  var desk=OpenDesktop(desktop,0,false,0x1ff);
  if(desk==IntPtr.Zero||!SetThreadDesktop(desk)){File.AppendAllText(work+"testlog","desktop "+desktop+" "+Marshal.GetLastWin32Error());return;}
  try{ShowForm(work,args);}catch(Exception e){File.AppendAllText(work+"testlog",e.ToString());}
 }
 static void ShowForm(string work,string[] args){
  bool again=Environment.GetEnvironmentVariable("STUDIO_SCENE")=="again";
  var f=new Form{StartPosition=FormStartPosition.Manual,ShowIcon=false,Text="Pixel 8",
     Bounds=new Rectangle(Arg(args,"x",180),Arg(args,"y",96),Arg(args,"width",264),Arg(args,"height",506))};
  f.Paint+=(s,e)=>{
    var g=e.Graphics;int w=f.ClientSize.Width,h=f.ClientSize.Height;
    g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    g.Clear(Color.FromArgb(18,46,50));
    using(var brush=new SolidBrush(Color.FromArgb(21,80,81)))g.FillEllipse(brush,-w/2,-w/2,w*2,w);
    using(var brush=new SolidBrush(Color.FromArgb(30,105,105)))g.FillEllipse(brush,-w/2,-w*2/3,w*2,w);
    using(var brush=new SolidBrush(Color.FromArgb(33,125,120)))g.FillEllipse(brush,-w/2,h-w/2,w*2,w);
    using(var brush=new SolidBrush(Color.FromArgb(112,213,199)))g.FillEllipse(brush,-w/2,h-w/3,w*2,w);
    var fmt=new StringFormat{Alignment=StringAlignment.Center};
    using(var font=new Font("Segoe UI",17,FontStyle.Bold))g.DrawString("Pixel 8",font,Brushes.White,w/2,h/2-30,fmt);
    using(var font=new Font("Segoe UI",10))g.DrawString("Тестовый экран",font,Brushes.White,w/2,h/2+6,fmt);
  };
  Action<string> snap=name=>{
   using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save(work+"shots/"+name+".png",System.Drawing.Imaging.ImageFormat.Png);}
   File.WriteAllText(work+"shots/"+name+".txt",f.Bounds.ToString());
  };
  bool moved=false;
  var timer=new System.Windows.Forms.Timer{Interval=100};
  var end=DateTime.UtcNow.AddSeconds(14);
  timer.Tick+=(s,e)=>{
   if(DateTime.UtcNow>end)f.Close();
   if(!again&&!moved&&File.Exists(work+"move")){
    moved=true;f.Bounds=new Rectangle(264,134,236,450);snap("screenMoved");
   }
  };
  f.Shown+=(s,e)=>{snap(again?"screenAgain":"screen");timer.Start();};
  Application.Run(f);
 }
 static int Main(string[] args){
  string work=AppDomain.CurrentDomain.BaseDirectory;
  string cmd=string.Join(" ",args);
  try{File.AppendAllText(work+"calls",cmd+"\n");}catch{}
  if(AppDomain.CurrentDomain.FriendlyName.StartsWith("scrcpy")){
   if(cmd=="--version")Console.WriteLine("scrcpy 3.3.4");
   else{
    var t=new Thread(()=>Display(work,args));t.Start();t.Join();
   }
   return 0;
  }
  if(cmd=="version")Console.WriteLine("Android Debug Bridge version 1.0.41\nVersion 36.0.2");
  if(cmd.StartsWith("connect ")){
   File.WriteAllText(work+"devices",args[1]+"\tdevice product:tokay model:Pixel_9 device:tokay transport_id:4\n");
   Console.WriteLine("connected to "+args[1]);
  }
  if(cmd.StartsWith("disconnect ")){
   File.WriteAllText(work+"devices","");
   Console.WriteLine("disconnected "+args[1]);
  }
  if(cmd.StartsWith("devices")){
   Console.WriteLine("List of devices attached");
   if(File.Exists(work+"devices"))Console.WriteLine(File.ReadAllText(work+"devices"));
  }
  if(cmd.Contains("shell")){
   if(cmd.Contains("wm size"))Console.WriteLine("Physical size: 1080x2400");
   else if(cmd.Contains("wm density"))Console.WriteLine("Physical density: 420");
   else if(cmd.Contains("wmx")){Console.Error.WriteLine("/system/bin/sh: wmx: not found");return 127;}
   else if(cmd.Contains("logcat")){
    Console.WriteLine("--------- beginning of system");
    for(int i=0;i<26;i++){Console.WriteLine("I/ActivityManager: Displayed com.android.settings/.Settings: +182ms");Thread.Sleep(1150);}
   }
   else if(cmd.Contains("version.release"))Console.WriteLine("15");
   else if(cmd.Contains("getprop"))Console.WriteLine(cmd.Contains("DEMOUSB")?"Pixel 8":"Pixel 9");
   else if(cmd.Contains("battery"))Console.WriteLine("Current Battery Service state:\n  status: 3\n  level: 84\n  scale: 100");
  }
  return 0;
 }
}
