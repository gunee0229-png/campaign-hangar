using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
namespace CampaignHangar {
 internal static class CcmLoginGeometry {
 sealed class Pixels:IDisposable {
  internal readonly int[] Values=new int[1280*720];
  internal Pixels(Bitmap image){using(var n=new Bitmap(1280,720,PixelFormat.Format32bppArgb)){
   using(var g=Graphics.FromImage(n))g.DrawImage(image,0,0,1280,720);
   var bits=n.LockBits(new Rectangle(0,0,1280,720),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
   try{for(int y=0;y<720;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),Values,y*1280,1280);}
   finally{n.UnlockBits(bits);}
  }}
  internal int At(int x,int y){return Values[y*1280+x];}
  public void Dispose(){Array.Clear(Values,0,Values.Length);}
 }
 internal static Rectangle[] FocusBands(Bitmap image){
  var bands=new List<Rectangle>();using(var n=new Pixels(image)){
   for(int y=40;y<680;y++){int begin=-1;
    for(int x=30;x<1250;x++){
     int pixel=n.At(x,y),r=(pixel>>16)&255,g=(pixel>>8)&255,b=pixel&255;
     bool blue=r>=20&&r<=100&&g>=110&&g<=200&&b>=225&&b-g>=55&&g-r>=55;
     if(blue&&begin<0)begin=x;
     if((!blue||x==1249)&&begin>=0){int width=x-begin;if(width>=40&&width<=650)bands.Add(new Rectangle(begin,y,width,1));begin=-1;}
    }
   }
  }return bands.ToArray();
 }
 static bool White(int pixel){
  int r=(pixel>>16)&255,g=(pixel>>8)&255,b=pixel&255;
  return r>190&&g>190&&b>190&&Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<35;
 }
 static bool WhiteFieldBridge(Pixels pixels,Rectangle upper,Rectangle lower){
  int left=Math.Max(upper.Left,lower.Left)+2,right=Math.Min(upper.Right,lower.Right)-3;
  if(left>=right)return false;
  // Text splits the interior into bands, but both inset field edges stay
  // white. A real inter-field gap breaks these edges even at small scales.
  for(int y=upper.Bottom;y<lower.Top;y++){
   bool leftWhite=false,rightWhite=false;
   // A focused empty field can place its caret on one inset column.
   // Require a continuous white edge strip; a real field gap has neither.
   for(int offset=-1;offset<=2;offset++){
    leftWhite|=White(pixels.At(left+offset,y));
    rightWhite|=White(pixels.At(right-offset,y));
   }
   if(!leftWhite&&!rightWhite)return false;
  }
  return true;
 }
 internal static Rectangle[] Fields(Bitmap image){
  var bands=new List<Rectangle>();using(var n=new Pixels(image)){
   for(int y=40;y<640;y++){int begin=-1;
    for(int x=30;x<1250;x++){
     int pixel=n.At(x,y),r=(pixel>>16)&255,g=(pixel>>8)&255,b=pixel&255;
     bool white=r>190&&g>190&&b>190&&Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<35;
     if(white&&begin<0)begin=x;
     if((!white||x==1249)&&begin>=0){int width=x-begin;if(width>=60&&width<=650){
      int index=bands.FindLastIndex(c=>c.Bottom==y&&Math.Abs(c.Left-begin)<=3&&Math.Abs(c.Width-width)<=6);
      if(index>=0){var c=bands[index];c.Height++;bands[index]=c;}else bands.Add(new Rectangle(begin,y,width,1));
     }begin=-1;}
    }
   }
  var broad=bands.Where(r=>r.Height>=2&&r.Height<=70).OrderBy(r=>r.Top).ToArray();var merged=new List<Rectangle>();
  foreach(var band in broad){int index=merged.FindLastIndex(r=>Math.Abs(r.Left-band.Left)<=3&&Math.Abs(r.Width-band.Width)<=6&&band.Top-r.Bottom>=0&&band.Bottom-r.Top<=70&&WhiteFieldBridge(n,r,band));
   if(index>=0)merged[index]=Rectangle.Union(merged[index],band);else merged.Add(band);}
  var fields=merged.Where(r=>r.Height>=12).OrderBy(r=>r.Top).ToArray();var pairs=new List<Rectangle[]>();
  for(int i=0;i<fields.Length;i++)for(int j=i+1;j<fields.Length;j++){var a=fields[i];var c=fields[j];int gap=c.Top-a.Bottom;
   if(Math.Abs(a.Left-c.Left)<=4&&Math.Abs(a.Width-c.Width)<=8&&gap>=2&&gap<=100)pairs.Add(new[]{a,c});}
  return pairs.Count==1?pairs[0]:new Rectangle[0];
  }
 }
 internal static double BorderBlue(Bitmap image,Rectangle field){
  using(var n=new Pixels(image)){double sum=0;int count=0;
   for(int y=field.Top-6;y<field.Bottom+6;y++)for(int x=field.Left-6;x<field.Right+6;x++){
    if(x<0||y<0||x>=1280||y>=720||field.Contains(x,y))continue;int pixel=n.At(x,y);sum+=Math.Max(0,(pixel&255)-((pixel>>16)&255));count++;}
   return count>0?sum/count:0;
  }
 }
 }
}
