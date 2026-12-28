<#
.SYNOPSIS
    Draws src/SystemTrace.Desktop/Assets/SystemTrace.ico at every size Windows uses. Windows only (System.Drawing).
    Below 32 pixels the bars and the X are placed on whole pixels, because a scaled-down drawing turns into a blur.

.PARAMETER Preview
    Also writes a PNG with the sizes side by side on light and dark, small ones enlarged.
#>
param(
    [string] $Icon = (Join-Path (Split-Path -Parent $PSScriptRoot) "src/SystemTrace.Desktop/Assets/SystemTrace.ico"),
    [string] $Preview
)

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.IO;
public static class Ico {
  static GraphicsPath Round(float x,float y,float w,float h,float r){ var p=new GraphicsPath(); float d=2*r; p.AddArc(x,y,d,d,180,90); p.AddArc(x+w-d,y,d,d,270,90); p.AddArc(x+w-d,y+h-d,d,d,0,90); p.AddArc(x,y+h-d,d,d,90,90); p.CloseFigure(); return p; }
  public static Bitmap Draw(int n){
    var b=new Bitmap(n,n,PixelFormat.Format32bppArgb); bool small=n<=24; float u=n/64f;
    Func<float,float> s=v=>small?(float)Math.Round(v*u):v*u; // Small sizes: bars on whole pixels, so they stay crisp.
    using(var g=Graphics.FromImage(b)) using(var bg=new SolidBrush(ColorTranslator.FromHtml("#223A6E"))) using(var bl=new SolidBrush(ColorTranslator.FromHtml("#6F9BFF"))) using(var rd=new SolidBrush(ColorTranslator.FromHtml("#FF4D4D"))){
      g.SmoothingMode=SmoothingMode.AntiAlias; g.PixelOffsetMode=PixelOffsetMode.HighQuality;
      g.FillPath(bg,Round(0,0,n,n,14*u));
      float w=s(13), gap=small?Math.Max(1,s(3.5f)):3.5f*u, x=small?(float)Math.Floor((n-3*w-2*gap)/2):9*u;
      float[] top={36,25,36}; float cx=0;
      for(int i=0;i<3;i++){ float y=s(top[i]); var br=i==2?rd:bl; if(small) g.FillRectangle(br,x,y,w,s(54)-y); else g.FillPath(br,Round(x,y,w,54*u-y,2.5f*u)); cx=x+w/2; x+=w+gap; }
      float r=6*u, cy=19*u;
      if(small){ int q=n==16?5:7, l=(int)(cx-q/2f), t0=n==16?1:n==20?1:2; g.SmoothingMode=SmoothingMode.None; g.PixelOffsetMode=PixelOffsetMode.Default;
        for(int i=0;i<q;i++){ foreach(int c in new[]{i,q-1-i}){ b.SetPixel(l+c,t0+i,rd.Color); if(n>16&&c+1<q) b.SetPixel(l+c+1,t0+i,rd.Color); if(n>16&&c>0&&c>q/2) b.SetPixel(l+c-1,t0+i,rd.Color); } } }
      else using(var pen=new Pen(rd.Color,6*u){StartCap=LineCap.Round,EndCap=LineCap.Round}){ g.DrawLine(pen,cx-r,cy-r,cx+r,cy+r); g.DrawLine(pen,cx+r,cy-r,cx-r,cy+r); }
    } return b; }
  static byte[] Entry(Bitmap b){
    int n=b.Width; var m=new MemoryStream(); if(n==256){ b.Save(m,ImageFormat.Png); return m.ToArray(); }
    var w=new BinaryWriter(m); w.Write(40); w.Write(n); w.Write(n*2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(n*n*4); w.Write(0L); w.Write(0L);
    for(int y=n-1;y>=0;y--) for(int x=0;x<n;x++) w.Write(b.GetPixel(x,y).ToArgb());
    w.Write(new byte[((n+31)/32*4)*n]); w.Flush(); return m.ToArray(); }
  public static void Save(string path,string sheet){
    int[] sizes={16,20,24,32,40,48,64,128,256}; var data=new List<byte[]>(); foreach(int n in sizes) using(var b=Draw(n)) data.Add(Entry(b));
    using(var w=new BinaryWriter(File.Create(path))){ w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int at=6+16*sizes.Length;
      for(int i=0;i<sizes.Length;i++){ byte d=(byte)(sizes[i]%256); w.Write(d); w.Write(d); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(data[i].Length); w.Write(at); at+=data[i].Length; }
      foreach(var d in data) w.Write(d); }
    if(string.IsNullOrEmpty(sheet)) return;
    using(var o=new Bitmap(1190,560)) using(var g=Graphics.FromImage(o)){ g.Clear(ColorTranslator.FromHtml("#f3f3f3")); g.FillRectangle(new SolidBrush(ColorTranslator.FromHtml("#202020")),0,280,1190,280);
      g.InterpolationMode=InterpolationMode.NearestNeighbor; g.PixelOffsetMode=PixelOffsetMode.Half;
      for(int row=0;row<2;row++){ int x=12; foreach(int n in new[]{256,48,32,24,20,16}) using(var b=Draw(n)){ g.DrawImage(b,x,row*280+12,n,n); if(n<256) g.DrawImage(b,x,row*280+90,160,160); x+=(n==256?256:160)+20; } }
      o.Save(sheet,ImageFormat.Png); } }
}
'@
[Ico]::Save($Icon, $Preview)
Write-Host "Wrote $Icon"
