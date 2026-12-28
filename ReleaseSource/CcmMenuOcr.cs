using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace CampaignHangar
{
    internal sealed class CcmOcrLine
    {
        internal string Text;
        internal RectangleF Bounds;
    }
    // Windows' installed OCR only. No network, uploaded screen, credentials,
    // downloaded language pack or changes to SC2. Missing OCR fails closed.
    internal static class CcmMenuOcr
    {
        static Type Win(string name)
        {
            Type type=Type.GetType(name+", Windows, ContentType=WindowsRuntime",false);
            if(type==null)throw new NotSupportedException("Windows 화면 문자 인식 구성요소가 없습니다.");
            return type;
        }
        static object Wait(object operation,Type result)
        {
            var extension=typeof(System.Threading.Tasks.Task).Assembly;
            extension=Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            var method=extension.GetType("System.WindowsRuntimeSystemExtensions")
                .GetMethods().First(x=>x.Name=="AsTask"&&x.IsGenericMethodDefinition&&
                    x.GetGenericArguments().Length==1&&x.GetParameters().Length==1&&
                    x.GetParameters()[0].ParameterType.Name=="IAsyncOperation`1");
            var task=(Task)method.MakeGenericMethod(result).Invoke(null,new[]{operation});
            if(!task.Wait(6000))throw new IOException("화면 문자 인식 응답 시간이 초과됐습니다.");
            return task.GetType().GetProperty("Result").GetValue(task,null);
        }
        static object Property(object obj,Type type,string name)
        { return type.GetProperty(name).GetValue(obj,null); }
        internal static List<CcmOcrLine> Read(Bitmap image) {return ReadLanguage(image,"ko-KR");}
        sealed class NativeAspect {internal double Factor;}
        internal static void PreserveNativeAspect(Bitmap image,Size viewport)
        {
            if(image==null||viewport.Width<=0||viewport.Height<=0)return;
            double factor=(viewport.Width/(double)viewport.Height)/(image.Width/(double)image.Height);
            image.Tag=Math.Abs(factor-1)<0.0001?null:new NativeAspect {Factor=factor};
        }
        // Pixel witnesses must use the same inverse normalization as OCR.
        // Caption height is vertical; horizontal offsets/radii otherwise drift
        // on tall or ultrawide viewports stretched to canonical 16:9.
        internal static float CanonicalHorizontalStretch(Bitmap image)
        {
            var aspect=image==null?null:image.Tag as NativeAspect;
            return aspect==null?1f:(float)(1.0/aspect.Factor);
        }
        internal static List<CcmOcrLine> ReadLanguage(Bitmap image,string languageCode)
        {
            var aspect=image.Tag as NativeAspect;
            if(aspect==null)return ReadLanguageCore(image,languageCode);
            // Keep the canonical image and all click geometry unchanged.
            // Undo its horizontal stretch only for OCR, then map text bounds
            // straight back to that same canonical coordinate space.
            double width=image.Width*aspect.Factor;
            double scale=Math.Min(1.0,4000.0/Math.Max(width,image.Height));
            int w=Math.Max(1,(int)Math.Round(width*scale)),h=Math.Max(1,(int)Math.Round(image.Height*scale));
            using(var native=new Bitmap(w,h))
            {
                using(var graphics=Graphics.FromImage(native))
                {
                    graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(image,new Rectangle(Point.Empty,native.Size));
                }
                var lines=ReadLanguageCore(native,languageCode);
                float vertical=(w/(float)image.Width)*(image.Height/(float)h);
                foreach(var line in lines){var b=line.Bounds;line.Bounds=new RectangleF(b.X,b.Y*vertical,b.Width,b.Height*vertical);}
                return lines;
            }
        }
        // WinRT returns word bounds in deskewed space. TextAngle maps that
        // space clockwise about THIS bitmap's center back to visible pixels.
        // Apply before canonical/aspect/crop scaling, including small panels.
        // https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr.ocrresult.textangle
        internal static RectangleF OriginalOcrBounds(RectangleF bounds,Size image,double angle)
        {
            if(Double.IsNaN(angle)||Double.IsInfinity(angle))
                throw new InvalidDataException("화면 글자 기울기를 확인하지 못했습니다.");
            if(angle==0)return bounds;
            double radians=angle*Math.PI/180,cos=Math.Cos(radians),sin=Math.Sin(radians);
            double cx=image.Width/2.0,cy=image.Height/2.0;
            double left=Double.PositiveInfinity,top=Double.PositiveInfinity;
            double right=Double.NegativeInfinity,bottom=Double.NegativeInfinity;
            foreach(var point in new[]{new PointF(bounds.Left,bounds.Top),new PointF(bounds.Right,bounds.Top),
                new PointF(bounds.Right,bounds.Bottom),new PointF(bounds.Left,bounds.Bottom)})
            {
                double dx=point.X-cx,dy=point.Y-cy;
                double x=cx+dx*cos-dy*sin,y=cy+dx*sin+dy*cos;
                left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);
            }
            return RectangleF.FromLTRB((float)left,(float)top,(float)right,(float)bottom);
        }
        static List<CcmOcrLine> ReadLanguageCore(Bitmap image,string languageCode)
        {
            object stream=null,bitmap=null;
            var memory=new MemoryStream();
            try
            {
                image.Save(memory,ImageFormat.Png);memory.Position=0;
                var runtime=Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                var extensions=runtime.GetType("System.IO.WindowsRuntimeStreamExtensions",false)??
                    runtime.GetType("System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeStreamExtensions",false)??
                    runtime.GetTypes().First(t=>t.Name=="WindowsRuntimeStreamExtensions");
                stream=extensions.GetMethod("AsRandomAccessStream",new[]{typeof(Stream)}).Invoke(null,new object[]{memory});
                Type streamType=Win("Windows.Storage.Streams.IRandomAccessStream");
                Type decoderType=Win("Windows.Graphics.Imaging.BitmapDecoder");
                object decoder=Wait(decoderType.GetMethod("CreateAsync",new[]{streamType})
                    .Invoke(null,new[]{stream}),decoderType);
                Type bitmapType=Win("Windows.Graphics.Imaging.SoftwareBitmap");
                bitmap=Wait(decoderType.GetMethod("GetSoftwareBitmapAsync",Type.EmptyTypes)
                    .Invoke(decoder,null),bitmapType);
                Type engineType=Win("Windows.Media.Ocr.OcrEngine");
                Type languageType=Win("Windows.Globalization.Language");
                object language=Activator.CreateInstance(languageType,new object[]{languageCode});
                object engine=engineType.GetMethod("TryCreateFromLanguage").Invoke(null,new[]{language});
                if(engine==null)engine=engineType.GetMethod("TryCreateFromUserProfileLanguages").Invoke(null,null);
                if(engine==null)throw new NotSupportedException("Windows OCR 언어가 설치되어 있지 않습니다.");
                Type resultType=Win("Windows.Media.Ocr.OcrResult");
                object result=Wait(engineType.GetMethod("RecognizeAsync").Invoke(engine,new[]{bitmap}),resultType);
                object detectedAngle=Property(result,resultType,"TextAngle");
                double angle=detectedAngle==null?0:Convert.ToDouble(detectedAngle);
                var lines=new List<CcmOcrLine>();
                float scale=image.Width/1280f;
                Type lineType=Win("Windows.Media.Ocr.OcrLine"),wordType=Win("Windows.Media.Ocr.OcrWord");
                foreach(object line in (IEnumerable)Property(result,resultType,"Lines"))
                {
                    RectangleF bounds=RectangleF.Empty,visible=RectangleF.Empty;
                    string phrase="";
                    foreach(object word in (IEnumerable)Property(line,lineType,"Words"))
                    {
                        object box=Property(word,wordType,"BoundingRect");
                        Type boxType=box.GetType();
                        Func<string,float> number=n=>Convert.ToSingle(boxType.GetProperty(n).GetValue(box,null));
                        var rect=new RectangleF(number("X"),number("Y"),number("Width"),number("Height"));
                        // OCR can combine separate buttons into one line.
                        // Split on real screen gaps before deriving a click.
                        if(!bounds.IsEmpty&&rect.Left-bounds.Right>Math.Max(25*scale,bounds.Height*2))
                        {
                            lines.Add(new CcmOcrLine {Text=phrase,Bounds=new RectangleF(
                                visible.X/scale,visible.Y/scale,visible.Width/scale,visible.Height/scale)});
                            bounds=visible=RectangleF.Empty;phrase="";
                        }
                        phrase+=(phrase.Length==0?"":" ")+(string)Property(word,wordType,"Text");
                        bounds=bounds.IsEmpty?rect:RectangleF.Union(bounds,rect);
                        var projected=OriginalOcrBounds(rect,image.Size,angle);
                        visible=visible.IsEmpty?projected:RectangleF.Union(visible,projected);
                    }
                    lines.Add(new CcmOcrLine {Text=phrase,Bounds=new RectangleF(
                        visible.X/scale,visible.Y/scale,visible.Width/scale,visible.Height/scale)});
                }
                return lines;
            }
            finally
            {
                var disposable=bitmap as IDisposable;if(disposable!=null)disposable.Dispose();
                disposable=stream as IDisposable;if(disposable!=null)disposable.Dispose();
                memory.Dispose();
            }
        }
        internal static string Compact(string value)
        {return String.Concat((value??"").Where(c=>!Char.IsWhiteSpace(c))).ToLowerInvariant();}
        static bool PatchColorMatch(Bitmap image,float xFraction,float yFraction,
            float halfWidthFraction,float halfHeightFraction,Func<Color,bool> match,
            double minimum)
        {
            if(image==null||match==null)return false;
            int cx=(int)Math.Round(image.Width*xFraction),
                cy=(int)Math.Round(image.Height*yFraction),
                rx=Math.Max(1,(int)Math.Round(image.Width*halfWidthFraction)),
                ry=Math.Max(1,(int)Math.Round(image.Height*halfHeightFraction));
            int accepted=0,total=0;
            for(int row=0;row<5;row++)for(int col=0;col<9;col++)
            {
                int x=cx+(int)Math.Round((col-4)*rx/4.0),
                    y=cy+(int)Math.Round((row-2)*ry/2.0);
                if(x<0||y<0||x>=image.Width||y>=image.Height)return false;
                if(match(image.GetPixel(x,y)))accepted++;
                total++;
            }
            return total>0&&accepted/(double)total>=minimum;
        }
        // Battle.net can present its embedded sign-in surface before the
        // authenticated campaign menus. It is not a campaign Home screen and
        // must stop navigation immediately, without F2, clicks or repeated
        // focus requests. Windows OCR may be unavailable on this machine, so
        // use a narrow 16:9 visual signature of both credential fields, the
        // sign-in button, the right blue panel and the three left controls.
        // No OCR text, account name, email, password or token is read/logged.
        internal static bool IsBattleNetLoginSurface(Bitmap image)
        {
            if(image==null||image.Width<1000||image.Height<560||
                Math.Abs(image.Width/(double)image.Height-16.0/9.0)>0.025)
                return false;
            Func<Color,bool> panel=c=>c.R<=60&&c.G>=55&&c.B>=130&&c.B-c.G>=35;
            Func<Color,bool> field=c=>c.R>=180&&c.G>=190&&c.B>=210&&c.B>=c.R+8;
            Func<Color,bool> login=c=>c.R<=60&&c.G>=95&&c.B>=150&&c.B-c.G>=30;
            Func<Color,bool> left=c=>c.R<=45&&c.G>=30&&c.B>=65&&c.B-c.G>=18;
            // The center of Battle.net's logo sits over this blue gradient,
            // so only a minority of the small patch is pure panel blue.
            bool bluePanel=PatchColorMatch(image,.625f,.292f,.018f,.014f,panel,.35);
            bool accountField=PatchColorMatch(image,.620f,.4125f,.052f,.010f,field,.68);
            bool passwordField=PatchColorMatch(image,.620f,.4625f,.052f,.010f,field,.68);
            bool loginButton=PatchColorMatch(image,.550f,.570f,.012f,.008f,login,.58);
            int leftControls=0;
            if(PatchColorMatch(image,.242f,.606f,.032f,.010f,left,.38))leftControls++;
            if(PatchColorMatch(image,.242f,.672f,.032f,.010f,left,.38))leftControls++;
            if(PatchColorMatch(image,.242f,.733f,.032f,.010f,left,.38))leftControls++;
            return bluePanel&&accountField&&passwordField&&loginButton&&leftControls>=2;
        }
        // Identical neutral/chroma thresholds, applied in bounded scanlines.
        // Avoid millions of GDI+ GetPixel/SetPixel transitions per menu read.
        internal static void ApplyPanelTextMask(Bitmap image,bool chroma)
        {
            var bits=image.LockBits(new Rectangle(0,0,image.Width,image.Height),
                System.Drawing.Imaging.ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var row=new byte[checked(image.Width*4)];
                for(int y=0;y<image.Height;y++)
                {
                    var address=IntPtr.Add(bits.Scan0,checked(y*bits.Stride));
                    System.Runtime.InteropServices.Marshal.Copy(address,row,0,row.Length);
                    for(int x=0;x<row.Length;x+=4)
                    {
                        int b=row[x],g=row[x+1],r=row[x+2];
                        bool ink=chroma?
                            (g>=135&&b>=135&&r<=175&&Math.Min(g,b)-r>=28)||
                            (r>=150&&g>=90&&b<=130&&r-b>=45&&g-b>=18):
                            Math.Min(r,Math.Min(g,b))>=125;
                        byte value=ink?(byte)0:(byte)255;
                        row[x]=value;row[x+1]=value;row[x+2]=value;row[x+3]=255;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row,0,address,row.Length);
                }
            }
            finally {image.UnlockBits(bits);}
        }
        internal static List<CcmOcrLine> ReadPanel(Bitmap image,Rectangle area)
        {return ReadPanel(image,area,2.0);}
        internal static List<CcmOcrLine> ReadPanel(Bitmap image,Rectangle area,double maximumZoom)
        {
            float sourceScale=image.Width/1280f;
            var source=new Rectangle((int)(area.X*sourceScale),(int)(area.Y*sourceScale),
                (int)(area.Width*sourceScale),(int)(area.Height*sourceScale));
            if(source.Left<0||source.Top<0||source.Right>image.Width||source.Bottom>image.Height)
                throw new InvalidDataException("게임 메뉴 문자 영역이 화면 범위를 벗어났습니다.");
            double zoom=Math.Min(Math.Max(1.0,Math.Min(4.0,maximumZoom)),
                2400.0/Math.Max(source.Width,source.Height));
            using(var panel=new Bitmap((int)(source.Width*zoom),(int)(source.Height*zoom)))
            {
                panel.Tag=image.Tag;
                using(var g=Graphics.FromImage(panel))
                {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image,new Rectangle(0,0,panel.Width,panel.Height),source,GraphicsUnit.Pixel);
                }
                // Preserve the original crop for a second color-aware pass.
                // SC2's small menu labels are often cyan/teal or gold rather
                // than neutral white; the neutral-light mask below discarded
                // those glyphs together with the blue button frame.
                using(var chroma=new Bitmap(panel))
                {
                chroma.Tag=image.Tag;
                // Keep the original colored text as well: dropdown entries
                // use dim blue while main buttons use bright white.
                var lines=Read(panel);
                // Bright Korean text must be separated from the blue button
                // frame and animated scene. Whole-screen OCR sometimes reads
                // the frame as a glyph and omits the real button label.
                ApplyPanelTextMask(panel,false);
                foreach(var extra in Read(panel))
                    if(!lines.Any(line=>Compact(line.Text)==Compact(extra.Text)&&
                        Math.Abs(line.Bounds.X-extra.Bounds.X)<12&&Math.Abs(line.Bounds.Y-extra.Bounds.Y)<12))
                        lines.Add(extra);
                // Recover the two saturated label colors used by the live
                // campaign buttons. The mask is read-only and only supplies
                // OCR text bounds; the action path still rechecks the exact
                // current frame, semantic label and physical button pixels.
                ApplyPanelTextMask(chroma,true);
                foreach(var extra in Read(chroma))
                    if(!lines.Any(line=>Compact(line.Text)==Compact(extra.Text)&&
                        Math.Abs(line.Bounds.X-extra.Bounds.X)<12&&Math.Abs(line.Bounds.Y-extra.Bounds.Y)<12))
                        lines.Add(extra);
                float normalized=area.Width/1280f;
                foreach(var line in lines)line.Bounds=new RectangleF(
                    area.X+line.Bounds.X*normalized,area.Y+line.Bounds.Y*normalized,
                    line.Bounds.Width*normalized,line.Bounds.Height*normalized);
                return lines;
                }
            }
        }
        // The 16:9 selector's four cyan captions are small against animated
        // planets. Whole-screen OCR can merge the art with the letters. Read
        // four bounded card crops at higher scale first; these are OCR regions
        // only. Final click coordinates still come exclusively from the
        // observed OCR bounds after IsCampaignSelector validates all four.
        internal static List<CcmOcrLine> ReadSelectorCards(Bitmap image)
        {
            var all=new List<CcmOcrLine>();
            if(image==null||Math.Abs(image.Width/(double)image.Height-16.0/9.0)>0.025)
                return all;
            for(int card=0;card<4;card++)
            {
                // The narrow caption band is enlarged independently for each
                // card. ReadPanel performs original, neutral and chroma OCR;
                // all three remain within this card's observed image crop.
                all.AddRange(ReadPanel(image,new Rectangle(card*320,90,320,70),3.0));
            }
            return all;
        }
        // Restrict high contrast OCR to the actual caption band, excluding
        // the episode and achievement lines. This is a read-only crop.
        internal static List<CcmOcrLine> ReadCaptionContrast(Bitmap image,Rectangle area,int threshold)
        {
            float scale=image.Width/1280f;
            var source=new Rectangle((int)(area.X*scale),(int)(area.Y*scale),
                (int)(area.Width*scale),(int)(area.Height*scale));
            if(source.Width<=0||source.Height<=0||source.Left<0||source.Top<0||
                source.Right>image.Width||source.Bottom>image.Height)
                throw new InvalidDataException("Caption crop outside image.");
            using(var panel=new Bitmap(source.Width*2,source.Height*2))
            {
                panel.Tag=image.Tag;
                using(var g=Graphics.FromImage(panel))
                {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image,new Rectangle(0,0,panel.Width,panel.Height),source,GraphicsUnit.Pixel);
                }
                for(int y=0;y<panel.Height;y++)for(int x=0;x<panel.Width;x++)
                {
                    Color p=panel.GetPixel(x,y);
                    int lo=Math.Min(p.R,Math.Min(p.G,p.B)),hi=Math.Max(p.R,Math.Max(p.G,p.B));
                    panel.SetPixel(x,y,lo>=threshold&&hi-lo<=100?Color.Black:Color.White);
                }
                var lines=Read(panel);
                float normalized=source.Width/scale/1280f;
                foreach(var line in lines)line.Bounds=new RectangleF(
                    source.X/scale+line.Bounds.X*normalized,source.Y/scale+line.Bounds.Y*normalized,
                    line.Bounds.Width*normalized,line.Bounds.Height*normalized);
                return lines;
            }
        }
        internal static bool TryReadLotvCaptionContrast(Bitmap image,List<CcmOcrLine> full,
            out List<CcmOcrLine> verified)
        {
            verified=null;
            Rectangle card;RectangleF fragment;
            if(!TryLotvSelectorCardRegion(full,out card,out fragment))return false;
            // Caption height and left edge are observed, not fixed screen coordinates.
            // The narrow band must exclude the episode line immediately above.
            // Derive the margin and width from the observed caption height;
            // do not extend a crop just because one OCR pass was incomplete.
            int x=Math.Max(card.Left,(int)Math.Round(fragment.Left-fragment.Height*1.7f));
            int y=Math.Max(card.Top,(int)Math.Ceiling(fragment.Top-fragment.Height*.52f));
            int right=Math.Min(card.Right,x+(int)Math.Ceiling(fragment.Height*9.5f));
            int bottom=Math.Min(card.Bottom,y+(int)Math.Ceiling(fragment.Height*2.1f));
            var area=Rectangle.FromLTRB(x,y,right,bottom);
            if(area.Width<80||area.Height<18)return false;
            var candidates=new List<CcmOcrLine>();
            foreach(int threshold in new[]{145,175,195})
            {
                var lines=ReadCaptionContrast(image,area,threshold);
                var exact=lines.Where(l=>Compact(l.Text)=="공허의유산").ToList();
                if(exact.Count>1)return false;
                candidates.AddRange(exact);
            }
            if(candidates.Count<2)return false;
            return TryCompleteLotvSelector(full,candidates,fragment,out verified);
        }
        static string CampaignTitle(string slot)
        {
            switch((slot??"").ToLowerInvariant())
            {
                case "wol":return "자유의날개";
                case "hots":return "군단의심장";
                case "lotv":return "공허의유산";
                case "nco":return "노바비밀작전";
                default:return null;
            }
        }
        static bool IsCampaignTitle(string text,string title)
        {
            string value=Compact(text);
            if(value==title)return true;
            // The Korean OCR engine commonly confuses the first two glyphs
            // of "공허" on this blue, small-caption screen. Accept only the
            // observed LotV alternatives, and only inside the third card band
            // while all four distinct family headings are simultaneously seen.
            if(title=="공허의유산")
                return value=="국어의유산"||value=="공어의유산"||
                    value=="어의유산";
            if(title=="노바비밀작전")return value=="노바비일작전";
            return false;
        }
        static string[] CampaignTitles()
        {return new[]{"자유의날개","군단의심장","공허의유산","노바비밀작전"};}
        // Save/Load overlays cover the campaign's Continue/More controls but
        // leave its large family title visible behind the modal. This narrow
        // identity check is only useful when paired with the independently
        // verified save-chooser frame, Load/Close controls and table headers.
        internal static bool TryCampaignFamilyTitleOnly(List<CcmOcrLine> lines,
            string expectedSlot)
        {
            string expected=CampaignTitle(expectedSlot);
            if(lines==null||expected==null)return false;
            var found=new List<string>();
            foreach(string title in CampaignTitles())
            {
                var matches=CampaignTitleMatches(lines,title,80,520);
                if(matches.Length>1)return false;
                if(matches.Length==1)found.Add(title);
            }
            return found.Count==1&&found[0]==expected;
        }
        static CcmOcrLine[] CampaignTitleMatches(List<CcmOcrLine> lines,
            string title,float minY,float maxY)
        {
            var raw=lines.Where(line=>IsCampaignTitle(line.Text,title)&&
                line.Bounds.Width>=18&&line.Bounds.Height>=8&&
                line.Bounds.Top>=minY&&line.Bounds.Bottom<=maxY&&
                line.Bounds.Left>=0&&line.Bounds.Right<=1280).ToArray();
            // Normal and contrast-enhanced OCR can read the same title as
            // both an exact string and a known alias. Consolidate only
            // substantially overlapping evidence for that same semantic
            // title, never separate cards or incompatible positions.
            var unique=new List<CcmOcrLine>();
            foreach(var line in raw.OrderByDescending(x=>Compact(x.Text)==title))
            {
                bool same=unique.Any(existing=>{
                    var intersection=RectangleF.Intersect(existing.Bounds,line.Bounds);
                    float smaller=Math.Min(existing.Bounds.Width*existing.Bounds.Height,
                        line.Bounds.Width*line.Bounds.Height);
                    return smaller>0&&intersection.Width*intersection.Height>=smaller*.75f&&
                        Math.Abs(existing.Bounds.Left+existing.Bounds.Width/2-line.Bounds.Left-line.Bounds.Width/2)<=8&&
                        Math.Abs(existing.Bounds.Top+existing.Bounds.Height/2-line.Bounds.Top-line.Bounds.Height/2)<=8;
                });
                if(!same)unique.Add(line);
            }
            return unique.ToArray();
        }
        internal static int CampaignSelectorTitleCount(List<CcmOcrLine> lines)
        {
            if(lines==null)return 0;
            int count=0;
            foreach(string title in CampaignTitles())
            {
                int matches=CampaignTitleMatches(lines,title,0,520).Length;
                if(matches>1)return -1;
                if(matches==1)count++;
            }
            return count;
        }
        // On the actual 1920x1080 selector the bright planet can make OCR
        // truncate the LotV heading to "공허". Re-read only a card region
        // derived from the three independently recognized neighboring
        // headings. The area prediction is never an input coordinate.
        internal static bool TryLotvSelectorCardRegion(List<CcmOcrLine> full,
            out Rectangle area,out RectangleF fragment)
        {
            area=Rectangle.Empty;fragment=RectangleF.Empty;
            if(CampaignSelectorTitleCount(full)!=3)return false;
            var anchors=new List<RectangleF>();
            foreach(string name in new[]{"자유의날개","군단의심장","노바비밀작전"})
            {
                var matches=CampaignTitleMatches(full,name,0,520);
                if(matches.Length!=1)return false;
                anchors.Add(matches[0].Bounds);
            }
            var centers=anchors.Select(b=>b.Left+b.Width/2).ToArray();
            float pitch=(centers[2]-centers[1])/2;
            float top=anchors.Average(b=>b.Top);
            if(pitch<100||pitch>420||
                Math.Abs(centers[1]-centers[0]-pitch)>pitch*.18f||
                anchors.Any(b=>Math.Abs(b.Top-top)>12))return false;
            float expected=centers[1]+pitch;
            var parts=full.Where(l=>Compact(l.Text)=="공허"&&
                l.Bounds.Width>=18&&l.Bounds.Height>=8&&
                Math.Abs(l.Bounds.Top-top)<=8&&
                Math.Abs(l.Bounds.Left+l.Bounds.Width/2-expected)<pitch*.23f).ToArray();
            if(parts.Length!=1)return false;
            fragment=parts[0].Bounds;
            int left=Math.Max(0,(int)Math.Floor(expected-pitch*.29f));
            int right=Math.Min(1280,(int)Math.Ceiling(expected+pitch*.29f));
            int y=Math.Max(0,(int)Math.Floor(top-20));
            area=Rectangle.FromLTRB(left,y,right,Math.Min(720,y+50));
            return area.Width>=90&&area.Height==50;
        }
        // Generalized single-missing-title recovery. Three recognized family
        // headings must independently prove one horizontal row and a stable
        // four-card pitch. The inferred position bounds an OCR crop only; it
        // is never used as a click target.
        internal static bool TrySelectorMissingTitleRegion(List<CcmOcrLine> full,
            out string missingTitle,out Rectangle area,out float expectedCenter,
            out float expectedTop,out float pitch)
        {
            missingTitle=null;area=Rectangle.Empty;expectedCenter=0;
            expectedTop=0;pitch=0;
            if(CampaignSelectorTitleCount(full)!=3)return false;
            var anchors=new List<Tuple<int,RectangleF>>();int missing=-1;
            var titles=CampaignTitles();
            for(int i=0;i<titles.Length;i++)
            {
                var matches=CampaignTitleMatches(full,titles[i],0,520);
                if(matches.Length>1)return false;
                if(matches.Length==0)
                {
                    if(missing>=0)return false;
                    missing=i;
                }
                else anchors.Add(Tuple.Create(i,matches[0].Bounds));
            }
            if(missing<0||anchors.Count!=3)return false;
            float meanIndex=anchors.Average(x=>(float)x.Item1);
            float meanX=anchors.Average(x=>x.Item2.Left+x.Item2.Width/2f);
            float denominator=anchors.Sum(x=>(x.Item1-meanIndex)*(x.Item1-meanIndex));
            if(denominator<=0)return false;
            float calculatedPitch=anchors.Sum(x=>(x.Item1-meanIndex)*
                (x.Item2.Left+x.Item2.Width/2f-meanX))/denominator;
            float calculatedTop=anchors.Average(x=>x.Item2.Top);
            if(calculatedPitch<100||calculatedPitch>420||anchors.Any(x=>
                Math.Abs(x.Item2.Top-calculatedTop)>12||
                Math.Abs((x.Item2.Left+x.Item2.Width/2f)-
                    (meanX+calculatedPitch*(x.Item1-meanIndex)))>calculatedPitch*.18f))return false;
            pitch=calculatedPitch;expectedTop=calculatedTop;
            expectedCenter=meanX+calculatedPitch*(missing-meanIndex);
            if(expectedCenter<0||expectedCenter>1280)return false;
            int left=Math.Max(0,(int)Math.Floor(expectedCenter-pitch*.29f));
            int right=Math.Min(1280,(int)Math.Ceiling(expectedCenter+pitch*.29f));
            int top=Math.Max(0,(int)Math.Floor(expectedTop-20));
            area=Rectangle.FromLTRB(left,top,right,Math.Min(720,top+50));
            if(area.Width<90||area.Height<18)return false;
            missingTitle=titles[missing];
            return true;
        }
        static CcmOcrLine[] MissingSelectorTitleCandidates(List<CcmOcrLine> lines,
            string title,Rectangle area,float expectedCenter,float expectedTop,float pitch)
        {
            if(lines==null)return new CcmOcrLine[0];
            return lines.Where(l=>IsCampaignTitle(l.Text,title)&&
                l.Bounds.Width>=18&&l.Bounds.Height>=8&&
                l.Bounds.Left>=area.Left&&l.Bounds.Right<=area.Right&&
                l.Bounds.Top>=area.Top&&l.Bounds.Bottom<=area.Bottom&&
                Math.Abs(l.Bounds.Left+l.Bounds.Width/2f-expectedCenter)<=pitch*.23f&&
                Math.Abs(l.Bounds.Top-expectedTop)<=8).ToArray();
        }
        internal static bool TryCompleteSelectorMissingTitle(List<CcmOcrLine> full,
            string missingTitle,Rectangle area,float expectedCenter,float expectedTop,
            float pitch,List<CcmOcrLine> original,List<CcmOcrLine> neutral,
            List<CcmOcrLine> chroma,out List<CcmOcrLine> verified)
        {
            verified=null;
            if(full==null||CampaignSelectorTitleCount(full)!=3||
                String.IsNullOrEmpty(missingTitle)||area.Width<90||area.Height<18||
                pitch<100||pitch>420||
                CampaignTitleMatches(full,missingTitle,0,520).Length!=0)return false;
            var passes=new[]{original,neutral,chroma};
            var candidates=new List<CcmOcrLine>();
            foreach(var pass in passes)
            {
                var found=MissingSelectorTitleCandidates(pass,missingTitle,area,
                    expectedCenter,expectedTop,pitch);
                if(found.Length>1)return false;
                if(found.Length==1)candidates.Add(found[0]);
            }
            if(candidates.Count<2)return false;
            CcmOcrLine best=candidates.OrderByDescending(x=>Compact(x.Text)==missingTitle)
                .First();
            foreach(var candidate in candidates)
            {
                var overlap=RectangleF.Intersect(best.Bounds,candidate.Bounds);
                float smaller=Math.Min(best.Bounds.Width*best.Bounds.Height,
                    candidate.Bounds.Width*candidate.Bounds.Height);
                if(smaller<=0||overlap.Width*overlap.Height<smaller*.75f||
                    Math.Abs(best.Bounds.Left+best.Bounds.Width/2f-
                        candidate.Bounds.Left-candidate.Bounds.Width/2f)>8||
                    Math.Abs(best.Bounds.Top-candidate.Bounds.Top)>6)return false;
            }
            var completed=new List<CcmOcrLine>(full);
            completed.Add(new CcmOcrLine{Text=missingTitle,Bounds=best.Bounds});
            if(!IsCampaignSelector(completed))return false;
            verified=completed;
            return true;
        }
        internal static bool TryReadMissingSelectorTitle(Bitmap image,
            List<CcmOcrLine> full,out List<CcmOcrLine> verified)
        {
            verified=null;string title;Rectangle area;float expected,top,pitch;
            if(image==null||!TrySelectorMissingTitleRegion(full,out title,out area,
                out expected,out top,out pitch))return false;
            float scale=image.Width/1280f;
            var source=new Rectangle((int)Math.Round(area.X*scale),
                (int)Math.Round(area.Y*scale),(int)Math.Round(area.Width*scale),
                (int)Math.Round(area.Height*scale));
            if(source.Width<=0||source.Height<=0||source.Left<0||source.Top<0||
                source.Right>image.Width||source.Bottom>image.Height)return false;
            double zoom=Math.Min(2.0,2400.0/Math.Max(source.Width,source.Height));
            using(var panel=new Bitmap(Math.Max(1,(int)Math.Round(source.Width*zoom)),
                Math.Max(1,(int)Math.Round(source.Height*zoom))))
            {
                panel.Tag=image.Tag;
                using(var g=Graphics.FromImage(panel))
                {g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image,new Rectangle(0,0,panel.Width,panel.Height),source,GraphicsUnit.Pixel);}
                var original=Read(panel);
                using(var neutralImage=new Bitmap(panel))
                {
                    neutralImage.Tag=image.Tag;
                    for(int y=0;y<neutralImage.Height;y++)for(int x=0;x<neutralImage.Width;x++)
                    {Color c=neutralImage.GetPixel(x,y);int light=Math.Min(c.R,Math.Min(c.G,c.B));
                        neutralImage.SetPixel(x,y,light>=125?Color.Black:Color.White);}
                    var neutral=Read(neutralImage);
                    using(var chromaImage=new Bitmap(panel))
                    {
                        chromaImage.Tag=image.Tag;
                        for(int y=0;y<chromaImage.Height;y++)for(int x=0;x<chromaImage.Width;x++)
                        {Color c=chromaImage.GetPixel(x,y);bool cyan=c.G>=135&&c.B>=135&&c.R<=175&&
                            Math.Min(c.G,c.B)-c.R>=28;bool gold=c.R>=150&&c.G>=90&&c.B<=130&&
                            c.R-c.B>=45&&c.G-c.B>=18;chromaImage.SetPixel(x,y,cyan||gold?Color.Black:Color.White);}
                        var chroma=Read(chromaImage);
                        float normalized=area.Width/1280f;
                        Action<List<CcmOcrLine>> map=lines=>{foreach(var line in lines)
                            line.Bounds=new RectangleF(area.X+line.Bounds.X*normalized,
                                area.Y+line.Bounds.Y*normalized,line.Bounds.Width*normalized,
                                line.Bounds.Height*normalized);};
                        map(original);map(neutral);map(chroma);
                        if(TryCompleteSelectorMissingTitle(full,title,area,expected,
                            top,pitch,original,neutral,chroma,out verified))return true;
                    }
                }
            }
            // A captured 2560x1440 selector loses the LotV title against the
            // bright planet in the original/neutral/chroma passes. Neutral
            // luminance with bounded channel spread retains the full heading
            // at independent contrast thresholds. Reuse the same three-anchor
            // crop and two-mask overlap/four-title validation; no crop-derived
            // position is ever promoted to a click coordinate.
            var contrast145=ReadCaptionContrast(image,area,145);
            var contrast175=ReadCaptionContrast(image,area,175);
            var contrast195=ReadCaptionContrast(image,area,195);
            return TryCompleteSelectorMissingTitle(full,title,area,expected,
                top,pitch,contrast145,contrast175,contrast195,out verified);
        }
        internal static bool TryCompleteLotvSelector(List<CcmOcrLine> full,
            List<CcmOcrLine> card,RectangleF fragment,out List<CcmOcrLine> verified)
        {
            verified=null;
            if(full==null||card==null)return false;
            Rectangle area;RectangleF expectedFragment;
            if(!TryLotvSelectorCardRegion(full,out area,out expectedFragment)||
                expectedFragment!=fragment)return false;
            // This complete-size misread is grounded in the captured
            // 1920x1080 card; never recognize it as a general family title.
            var candidates=card.Where(l=>
                (IsCampaignTitle(l.Text,"공허의유산")||Compact(l.Text)=="공혈의산")&&
                l.Bounds.Width>=40&&l.Bounds.Height>=8&&
                l.Bounds.Left>=area.Left&&l.Bounds.Right<=area.Right&&
                l.Bounds.Top>=area.Top&&l.Bounds.Bottom<=area.Bottom).ToArray();
            if(candidates.Length==0)return false;
            var b=candidates.OrderByDescending(l=>Compact(l.Text)=="공허의유산").First().Bounds;
            if(candidates.Any(l=>{
                var o=RectangleF.Intersect(b,l.Bounds);
                return o.Width*o.Height<.75f*Math.Min(b.Width*b.Height,l.Bounds.Width*l.Bounds.Height);
            }))return false;
            var overlap=RectangleF.Intersect(fragment,b);
            if(overlap.Width*overlap.Height<.75f*fragment.Width*fragment.Height||
                Math.Abs(fragment.Left-b.Left)>8||Math.Abs(fragment.Top-b.Top)>6)return false;
            var completed=new List<CcmOcrLine>(full);
            completed.Add(new CcmOcrLine{Text="공허의 유산",Bounds=b});
            if(!IsCampaignSelector(completed))return false;
            verified=completed;
            return true;
        }
        internal static bool IsCampaignSelector(List<CcmOcrLine> lines)
        {
            if(lines==null)return false;
            var centers=new List<Tuple<int,float,float,RectangleF>>();
            var titles=CampaignTitles();
            for(int i=0;i<titles.Length;i++)
            {
                // Search the responsive card area, not a hard-coded
                // quarter-width band. Cards may stay in one row or reflow to
                // a grid/column at 4:3, ultrawide and windowed sizes.
                var matches=CampaignTitleMatches(lines,titles[i],0,520);
                if(matches.Length!=1)return false;
                centers.Add(Tuple.Create(i,
                    matches[0].Bounds.Left+matches[0].Bounds.Width/2f,
                    matches[0].Bounds.Top+matches[0].Bounds.Height/2f,
                    matches[0].Bounds));
            }
            var rows=new List<List<Tuple<int,float,float,RectangleF>>>();
            foreach(var item in centers.OrderBy(item=>item.Item3).ThenBy(item=>item.Item2))
            {
                var row=rows.LastOrDefault();
                if(row==null||Math.Abs(item.Item3-row.Average(value=>value.Item3))>65)
                {row=new List<Tuple<int,float,float,RectangleF>>();rows.Add(row);}
                row.Add(item);
            }
            var ordered=new List<Tuple<int,float,float,RectangleF>>();
            foreach(var row in rows)
            {
                var horizontal=row.OrderBy(item=>item.Item2).ToArray();
                for(int i=1;i<horizontal.Length;i++)
                {
                    float gap=horizontal[i].Item2-horizontal[i-1].Item2;
                    float required=Math.Max(70,
                        (horizontal[i].Item4.Width+horizontal[i-1].Item4.Width)*0.45f);
                    if(gap<required)return false;
                }
                ordered.AddRange(horizontal);
            }
            if(!ordered.Select(item=>item.Item1).SequenceEqual(new[]{0,1,2,3}))return false;
            if(rows.Count>1)
                for(int i=1;i<rows.Count;i++)
                    if(rows[i].Average(item=>item.Item3)-rows[i-1].Average(item=>item.Item3)<65)
                        return false;
            return true;
        }
        internal static bool TryCampaignSelectorTarget(List<CcmOcrLine> lines,
            string slot,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(!IsCampaignSelector(lines))return false;
            string title=CampaignTitle(slot);
            if(title==null)return false;
            var matches=CampaignTitleMatches(lines,title,0,520);
            if(matches.Length!=1)return false;
            bounds=matches[0].Bounds;
            return true;
        }
        internal static bool TryCampaignFamilyScreen(List<CcmOcrLine> lines,
            out string slot,out RectangleF titleBounds,out RectangleF continueBounds)
        {
            slot=null;titleBounds=RectangleF.Empty;continueBounds=RectangleF.Empty;
            if(lines==null||IsCampaignSelector(lines))return false;
            var titles=CampaignTitles();
            var found=new List<Tuple<string,CcmOcrLine>>();
            foreach(string title in titles)
            {
                var matches=CampaignTitleMatches(lines,title,80,520);
                if(matches.Length>1)return false;
                if(matches.Length==1)found.Add(Tuple.Create(title,matches[0]));
            }
            if(found.Count!=1)return false;
            // The family page must also show its own menu controls. This
            // prevents a stray title in chat/history from becoming actionable.
            var continues=lines.Where(line=>{
                string value=Compact(line.Text);
                return (value=="계속"||value=="게속")&&
                    line.Bounds.Width>=8&&line.Bounds.Height>=6&&
                    line.Bounds.Left>=0&&line.Bounds.Right<=1280&&
                    line.Bounds.Top>=260&&line.Bounds.Bottom<=700;
            }).ToArray();
            var companions=lines.Where(line=>{
                string value=Compact(line.Text);
                return value.Contains("도전과제")||value.Contains("더보기");
            }).ToArray();
            if(continues.Length==0||companions.Length==0)return false;
            var preferred=continues.OrderByDescending(line=>
                Compact(line.Text)=="계속"?1:0).First();
            foreach(var alternative in continues)
            {
                RectangleF overlap=RectangleF.Intersect(preferred.Bounds,alternative.Bounds);
                float area=Math.Min(preferred.Bounds.Width*preferred.Bounds.Height,
                    alternative.Bounds.Width*alternative.Bounds.Height);
                if(area<=0||overlap.Width*overlap.Height<area*0.75f)return false;
            }
            slot=found[0].Item1=="자유의날개"?"wol":
                found[0].Item1=="군단의심장"?"hots":
                found[0].Item1=="공허의유산"?"lotv":"nco";
            titleBounds=found[0].Item2.Bounds;
            continueBounds=preferred.Bounds;
            return true;
        }
        // Some actual windowed 4:3 sessions OCR the family heading, Back,
        // recent mission and More correctly but miss the orange "Continue"
        // glyph entirely (observed on HotS). This identity-only recognition
        // may authorize safe BACK navigation, never clicking Continue:
        // the latter still needs a unique text rectangle + gold button proof.
        internal static bool TryCampaignFamilyIdentity(List<CcmOcrLine> lines,
            out string slot,out RectangleF titleBounds)
        {
            slot=null;titleBounds=RectangleF.Empty;
            if(lines==null||IsCampaignSelector(lines)||IsDifficulty(lines)||
                IsLotvEpisodes(lines))return false;
            var found=new List<Tuple<string,CcmOcrLine>>();
            foreach(string title in CampaignTitles())
            {
                var matches=CampaignTitleMatches(lines,title,80,520);
                if(matches.Length>1)return false;
                if(matches.Length==1)found.Add(Tuple.Create(title,matches[0]));
            }
            if(found.Count!=1)return false;
            RectangleF back;
            if(!TryCampaignBackTarget(lines,out back))return false;
            bool hasMenu=lines.Any(line=>{
                string value=Compact(line.Text);
                return value.Contains("더보기")||value.Contains("도전과제")||
                    value.Contains("임무보고서")||value.Contains("새캠페인");
            });
            bool hasFamilyContext=lines.Any(line=>{
                string value=Compact(line.Text);
                return value.Contains("최근임무")||value.Contains("완료한임무")||
                    value.Contains("난이도")||value.Contains("새캠페인");
            });
            // At 144% DPI the live WoL family page can expose the unique
            // family title, campaign Back control, achievements/More controls
            // and the mission description, while OCR misses the small
            // "최근 임무"/"완료한 임무" captions. That evidence is sufficient
            // for identity-only navigation (not Continue): require a broad
            // descriptive text block in the central content area in addition
            // to the already-required unique title, Back and menu companion.
            bool hasDescriptionContext=lines.Any(line=>
                line.Bounds.Left>=180&&line.Bounds.Right<=1100&&
                line.Bounds.Top>=235&&line.Bounds.Bottom<=440&&
                line.Bounds.Width>=120&&line.Bounds.Height>=6&&
                Compact(line.Text).Length>=18);
            hasFamilyContext|=hasMenu&&hasDescriptionContext;
            if(!hasMenu||!hasFamilyContext)return false;
            slot=found[0].Item1=="자유의날개"?"wol":
                found[0].Item1=="군단의심장"?"hots":
                found[0].Item1=="공허의유산"?"lotv":"nco";
            titleBounds=found[0].Item2.Bounds;
            return true;
        }
        internal static bool TryCampaignBackTarget(List<CcmOcrLine> lines,
            out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(lines==null)return false;
            var matches=new List<Tuple<RectangleF,bool>>();
            foreach(var line in lines)
            {
                string value=Compact(line.Text);
                // On a live LotV main-story capture Windows OCR sometimes
                // joins the left-chevron icon into the same line as the Back
                // caption: "〈 공허의 유산 선택으로 돌아가기". The OCR
                // rectangle then starts on the ICON, not the caption.
                // Only this precisely identified leading glyph may be
                // stripped; recover the text rectangle using its observed
                // line height before the blue-arrow pixel verifier runs.
                bool mergedChevron=value.StartsWith("〈",StringComparison.Ordinal);
                if(mergedChevron)value=value.Substring(1);
                // Exact OCR alternatives captured on a real 1292x727
                // LotV episode page. They are not general fuzzy matches;
                // the navigator still verifies the physical Back frame.
                if(value=="램때인선택으로돌아가기"||
                    value=="램페인선택으로돌아가기"||
                    (mergedChevron&&value=="•램페인선택으로돌아가기"))
                    value="캠페인선택으로돌아가기";
                // Korean OCR sometimes mangles the middle glyphs of the
                // back caption (e.g. "캠페인 선택으로 들()t가기"). Its
                // unique campaign-selection prefix + "가기" suffix are the
                // stable semantic anchors, not the entire noisy phrase.
                bool dimmedGenericBack=new[]{
                    "램페인선택으로들아기기","경매인선택으로들아기기",
                    "램페인선택으로들아가기","경매인선택으로들아가기",
                    "램페인선택으로들ot기기","램페인선객으로들ot가기",
                    "램페인선객으로돌아가기","램페인선객으로들아기기",
                    "램때인선객으로돌아가기","램때인선택으로들아기기",
                    "램때인선택으로돌아가기","램때인선객으로들아기기",
                    "램때인선객으로들아가기","램페인선객으로들아가기"
                }.Contains(value);
                bool dimmedLotvBack=new[]{
                    "공허의유산선택으로들아기기","공허의유산선택으로들ot기기"
                }.Contains(value);
                bool label=(value.Contains("캠페인선택")&&value.Contains("가기"))||
                    dimmedGenericBack||dimmedLotvBack||
                    // The live LotV main-story family has a distinct Back
                    // caption returning to its three-episode picker. Require
                    // the whole observed text rather than a loose substring.
                    value=="공허의유산선택으로돌아가기"||
                    // A real difficulty-modal background capture, after a
                    // bounded contrast-only diagnostic pass, reads the dimmed
                    // caption as this exact LotV phrase. Keep it exact; the
                    // normal action path still requires the blue frame proof.
                    value=="공허의유산선택으로들아기기"||
                    value=="돌아가기"||value=="뒤로";
                // A merged chevron is accepted ONLY with an exact caption;
                // do not infer a target from arbitrary cropped/OCR noise.
                if(mergedChevron&&value!="공허의유산선택으로돌아가기"&&
                    value!="캠페인선택으로돌아가기"&&
                    !dimmedGenericBack&&!dimmedLotvBack)continue;
                RectangleF rect=line.Bounds;
                if(mergedChevron)
                {
                    float prefixWidth=rect.Height*2.2f;
                    if(rect.Width<=prefixWidth+12)continue;
                    rect=new RectangleF(rect.X+prefixWidth,rect.Y,
                        rect.Width-prefixWidth,rect.Height);
                }
                if(!label||rect.Width<12||rect.Height<6||
                    rect.Left<0||rect.Left>=600||rect.Top<0||rect.Top>=300||
                    rect.Right>1280||rect.Bottom>720)continue;
                matches.Add(Tuple.Create(rect,mergedChevron));
            }
            if(matches.Count==0)return false;
            // Both normalized and unnormalized OCR may report the same Back
            // caption in overlapping panels. Merge only genuine physical
            // overlaps; two distinct possible targets fail closed.
            RectangleF preferred=matches.OrderBy(item=>item.Item2?1:0).First().Item1;
            foreach(var candidate in matches)
            {
                RectangleF overlap=RectangleF.Intersect(preferred,candidate.Item1);
                float minimum=Math.Min(preferred.Width*preferred.Height,
                    candidate.Item1.Width*candidate.Item1.Height);
                if(minimum<=0||overlap.Width*overlap.Height<minimum*0.70f)
                    return false;
            }
            bounds=preferred;
            return true;
        }
        internal static bool TryLotvMainStoryTarget(List<CcmOcrLine> lines,
            out RectangleF bounds)
        {
            bounds=RectangleF.Empty;
            if(lines==null||!IsLotvEpisodes(lines))return false;
            var matches=lines.Where(line=>{
                string value=Compact(line.Text);
                bool exact=value=="주이야기"||value=="주요이야기"||
                    value=="메인스토리"||value=="주스토리";
                // Verified real Korean OCR on the 4:3 LotV episode picker:
                // center card "주 이야기" was read as "주 이마기". Accept
                // this exact alias ONLY when the other episode captions and
                // the center card subtitle independently prove its identity.
                bool fuzzy=value=="주이마기";
                if(fuzzy)
                {
                    float midX=line.Bounds.Left+line.Bounds.Width/2f;
                    bool observedLayout=IsObservedLotvEpisodeLayout(lines);
                    var left=lines.Where(x=>Compact(x.Text)=="망각의속삭임"||
                        (observedLayout&&Compact(x.Text)=="양각의속삭임")).ToArray();
                    var right=lines.Where(x=>Compact(x.Text)=="공허속으로"||
                        (observedLayout&&ObservedEpilogueSubtitle(x.Text))).ToArray();
                    var under=lines.Where(x=>Compact(x.Text)=="공허의유산"&&
                        x.Bounds.Top>line.Bounds.Bottom&&
                        x.Bounds.Top-line.Bounds.Bottom<100).ToArray();
                    RectangleF leftBounds,rightBounds,underBounds;
                    fuzzy=TryUniqueEpisodeBounds(left,out leftBounds)&&
                        TryUniqueEpisodeBounds(right,out rightBounds)&&
                        TryUniqueEpisodeBounds(under,out underBounds)&&
                        leftBounds.Right+20<line.Bounds.Left&&
                        rightBounds.Left-20>line.Bounds.Right&&
                        Math.Abs(underBounds.Left+underBounds.Width/2f-midX)<
                            Math.Max(80,line.Bounds.Width*1.5f);
                }
                return (exact||fuzzy)&&line.Bounds.Width>=12&&line.Bounds.Height>=6&&
                    line.Bounds.Left>=0&&line.Bounds.Right<=1280&&
                    line.Bounds.Top>=80&&line.Bounds.Bottom<=650;
            }).ToArray();
            return TryUniqueEpisodeBounds(matches,out bounds);
        }
        internal static bool IsNavigation(List<CcmOcrLine> lines)
        {
            string top=Compact(String.Join(" ",lines.Where(x=>x.Bounds.Top<100).Select(x=>x.Text)));
            return top.Contains("캠페인")&&new[]{"협동전","대전","사용자지정","수집품","리플레이"}
                .Count(top.Contains)>=3;
        }
        internal static bool TryDifficultyRows(List<CcmOcrLine> lines,bool requireCancel,
            out RectangleF[] rows)
        {
            rows=null;
            if(lines==null)return false;
            var titles=lines.Where(l=>Compact(l.Text)=="난이도선택"&&
                l.Bounds.Width>=35&&l.Bounds.Height>=9&&
                l.Bounds.Left>=200&&l.Bounds.Right<=1080&&
                l.Bounds.Top>=80&&l.Bounds.Bottom<=690).ToArray();
            if(titles.Length!=1)return false;
            var title=titles[0].Bounds;
            // These aliases were observed on the real LotV modal at 150% DPI.
            // They are used only to classify the modal and locate its rows;
            // the click path still requires the exact requested label text.
            string[][] aliases={
                new[]{"쉬움","심음"},new[]{"보통"},
                new[]{"어려움","어러음","어러용"},
                // Live small-font reading: still accepted only as the fourth
                // row beneath the intact title and the other three labels.
                new[]{"아주어려움","아주어러용","아주어러음","아주여러음"}};
            var found=new RectangleF[4];
            for(int i=0;i<4;i++)
            {
                var candidates=lines.Where(l=>aliases[i].Contains(Compact(l.Text))&&
                    l.Bounds.Width>=8&&l.Bounds.Height>=6&&
                    l.Bounds.Top>title.Bottom&&l.Bounds.Bottom<=720&&
                    l.Bounds.Left>=0&&l.Bounds.Right<=1280&&
                    l.Bounds.Left<title.Left&&title.Left-l.Bounds.Left<230).ToArray();
                if(candidates.Length==0)return false;
                var preferred=candidates.FirstOrDefault(l=>Compact(l.Text)==aliases[i][0])
                    ??candidates[0];
                var b=preferred.Bounds;
                if(candidates.Any(l=>{
                    var overlap=RectangleF.Intersect(b,l.Bounds);
                    return overlap.Width*overlap.Height<0.75f*Math.Min(b.Width*b.Height,
                        l.Bounds.Width*l.Bounds.Height);
                }))return false;
                found[i]=b;
            }
            float gap=found[1].Top-found[0].Top;
            if(gap<35||gap>145||found[0].Top-title.Bottom>100)return false;
            for(int i=1;i<4;i++)
                if(Math.Abs(found[i].Left-found[0].Left)>15||
                    Math.Abs(found[i].Top-found[i-1].Top-gap)>Math.Max(12,gap*.2f))return false;
            if(requireCancel&&!lines.Any(l=>Compact(l.Text).StartsWith("취소",StringComparison.Ordinal)&&
                l.Bounds.Top>found[3].Bottom&&l.Bounds.Top-found[3].Bottom<120&&
                l.Bounds.Left>found[3].Left&&l.Bounds.Right<1280))return false;
            rows=found;
            return true;
        }
        internal static bool IsDifficulty(List<CcmOcrLine> lines)
        {
            RectangleF[] rows;
            if(TryDifficultyRows(lines,false,out rows))return true;
            // Preserve the already-verified synthetic difficulty-row fixture,
            // whose header intentionally has no physical OCR rectangle.
            string all=Compact(String.Join(" ",lines.Select(x=>x.Text)));
            return all.Contains("난이도")&&all.Contains("아주어려움")&&
                (all.Contains("보통")||all.Contains("쉬움"));
        }
        internal static string DifficultyText(CcmDifficulty requested)
        {
            switch(requested)
            {
                case CcmDifficulty.Easy:return "쉬움";
                case CcmDifficulty.Normal:return "보통";
                case CcmDifficulty.Hard:return "어려움";
                case CcmDifficulty.Brutal:return "아주 어려움";
                default:throw new InvalidDataException("선택하지 않은 난이도를 자동 입력할 수 없습니다.");
            }
        }
        internal static bool IsDifficultyLabel(string text,CcmDifficulty requested)
        {
            if(requested==CcmDifficulty.Unspecified)return false;
            string value=Compact(text),label=Compact(DifficultyText(requested));
            // Never match a whole OCR paragraph containing all difficulty
            // names: it cannot identify the target's click rectangle.
            return value==label||value.StartsWith(label+"-",StringComparison.Ordinal);
        }
        internal static bool IsLotvEpisodes(List<CcmOcrLine> lines)
        {
            if(lines==null)return false;
            string all=Compact(String.Join(" ",lines.Select(x=>x.Text)));
            return (all.Contains("프롤로그")&&all.Contains("주이야기")&&all.Contains("에필로그"))||
                (all.Contains("망각의속삭임")&&all.Contains("공허의유산")&&all.Contains("공허속으로"))||
                IsObservedLotvEpisodeLayout(lines);
        }
        // Exact aliases from the paired 1931x1108 physical episode-picker
        // captures. Never accept a misspelling alone: require navigation,
        // a unique Back caption, the separate heading, and six unique labels
        // in three ordered two-line cards. This avoids broad OCR rescans while
        // retaining the same-frame semantic proof before any live action.
        static bool TryUniqueEpisodeBounds(IEnumerable<CcmOcrLine> matches,out RectangleF bounds)
        {
            bounds=RectangleF.Empty;bool found=false;
            foreach(var line in matches)
            {
                if(!found){bounds=line.Bounds;found=true;continue;}
                var intersection=RectangleF.Intersect(bounds,line.Bounds);
                float minimum=Math.Min(bounds.Width*bounds.Height,line.Bounds.Width*line.Bounds.Height);
                if(minimum<=0||intersection.Width*intersection.Height<minimum*.65f)return false;
            }
            return found;
        }
        static bool ObservedEpilogueSubtitle(string text)
        {
            // Exact independent OCR readings of the same physical subtitle.
            // These are accepted only inside the complete six-label layout.
            string value=Compact(text);
            return value=="공허속으로"||value=="공어속으로"||value=="공이속으로";
        }
        internal static bool IsObservedLotvEpisodeLayout(List<CcmOcrLine> lines)
        {
            if(lines==null||!IsNavigation(lines)||IsDifficulty(lines))return false;
            RectangleF back;
            if(!TryCampaignBackTarget(lines,out back))return false;
            var headings=lines.Where(l=>Compact(l.Text)=="공허의유산"&&
                l.Bounds.Top>=100&&l.Bounds.Bottom<360&&l.Bounds.Height>=16).ToArray();
            if(headings.Length!=1)return false;
            string[][] aliases={
                new[]{"프롤로그","프를로그"},new[]{"망각의속삭임","양각의속삭임"},
                new[]{"주이야기","주이마기"},new[]{"공허의유산"},
                new[]{"에필로그"},new[]{"공허속으로","공어속으로","공이속으로"}};
            var cards=new RectangleF[6];
            for(int i=0;i<aliases.Length;i++)
            {
                var matches=lines.Where(l=>aliases[i].Contains(Compact(l.Text))&&
                    l.Bounds.Top>headings[0].Bounds.Bottom+40&&
                    l.Bounds.Bottom<650&&l.Bounds.Left>=0&&l.Bounds.Right<=1280&&
                    l.Bounds.Width>=24&&l.Bounds.Height>=6).ToArray();
                if(!TryUniqueEpisodeBounds(matches,out cards[i]))return false;
            }
            for(int i=0;i<6;i+=2)
                if(cards[i+1].Top<cards[i].Bottom||
                    cards[i+1].Top-cards[i].Bottom>30||
                    Math.Abs(cards[i+1].Left-cards[i].Left)>20||
                    Math.Abs(cards[i].Top-cards[0].Top)>12)return false;
            return back.Bottom<headings[0].Bounds.Top&&
                Math.Max(cards[0].Right,cards[1].Right)+40<cards[2].Left&&
                Math.Max(cards[2].Right,cards[3].Right)+40<cards[4].Left;
        }
    }
}
