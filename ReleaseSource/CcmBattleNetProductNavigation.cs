using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Accessibility;

namespace CampaignHangar
{
    internal static partial class CcmCampaignLaunch
    {
        static int battleNetProductTaskInFlight;
        [DllImport("user32.dll",EntryPoint="SetThreadDpiAwarenessContext")]
        static extern IntPtr BattleNetSetThreadDpiAwarenessContext(IntPtr context);
        // MSAA accLocation returns physical screen pixels. WinForms and async
        // continuations can enter with a different thread DPI context, making
        // GetWindowRect virtualized while the accessibility rectangles remain
        // physical. Keep each synchronous observation/action in one physical
        // coordinate space, then restore the caller's context before returning.
        sealed class BattleNetPhysicalScope : IDisposable
        {
            readonly IntPtr previous;
            internal BattleNetPhysicalScope()
            {
                previous=BattleNetSetThreadDpiAwarenessContext(new IntPtr(-4));
                if(previous==IntPtr.Zero)
                    previous=BattleNetSetThreadDpiAwarenessContext(new IntPtr(-3));
                if(previous==IntPtr.Zero)
                    throw new IOException("Battle.net 물리 화면 좌표를 확인하지 못했습니다.");
            }
            public void Dispose(){BattleNetSetThreadDpiAwarenessContext(previous);}
        }
        [DllImport("oleacc.dll")]
        static extern int AccessibleObjectFromWindow(IntPtr window,uint objectId,
            ref Guid interfaceId,[MarshalAs(UnmanagedType.Interface)] out object accessible);
        [DllImport("oleacc.dll")]
        static extern int AccessibleChildren(IAccessible container,int start,int count,
            [Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] object[] children,
            out int obtained);
        [StructLayout(LayoutKind.Sequential)]
        struct BattleNetPoint
        {
            internal int X,Y;
            internal BattleNetPoint(int x,int y){X=x;Y=y;}
        }
        [DllImport("user32.dll",EntryPoint="WindowFromPoint")]
        static extern IntPtr BattleNetWindowFromPoint(BattleNetPoint point);
        [DllImport("user32.dll",EntryPoint="GetAncestor")]
        static extern IntPtr BattleNetRootWindow(IntPtr window,uint flags);

        sealed class BattleNetProductTab
        {
            internal IAccessible Owner;
            internal object Child;
            internal Rectangle Bounds;
            internal int State;
            internal bool PlayButton, Overflow, NavigationScoped;
        }

        // This identifies a navigation tab, never a Play/Install/Update button.
        // A tab's SELECTED state can remain set on the Battle.net home page.
        // Always request this exact product once before checking its Play state.
        internal static bool IsStarCraftProductTab(string name,int role,int state,
            Rectangle bounds,Rectangle window)
        {
            string exact=(name??"").Replace("\u00ae","").Replace("\u2122","").Trim();
            return (String.Equals(exact,"스타크래프트 II",StringComparison.Ordinal)||
                String.Equals(exact,"StarCraft II",StringComparison.OrdinalIgnoreCase))&&
                role==37&&(state&(0x1|0x8000|0x10000))==0&&
                bounds.Width>=16&&bounds.Height>=16&&
                window.Contains(bounds);
        }

        internal static bool IsQualifiedStarCraftPlayButton(string name,int role,int state,
            Rectangle bounds,Rectangle window)
        {
            bool qualified=(name??"").StartsWith("플레이: 스타크래프트 II,",StringComparison.Ordinal)||
                (name??"").StartsWith("Play: StarCraft II,",StringComparison.OrdinalIgnoreCase);
            return qualified&&role==43&&(state&(0x1|0x8000|0x10000))==0&&
                window.Width>=640&&window.Height>=360&&window.Contains(bounds)&&
                bounds.Width>=40&&bounds.Height>=20;
        }

        internal static bool IsFavoritesOverflow(string name,int role,int state,
            Rectangle bounds,Rectangle window)
        {
            return role==43 && (state&(0x1|0x8000|0x10000))==0 &&
                bounds.Width>=16 && bounds.Height>=16 && window.Contains(bounds) &&
                System.Text.RegularExpressions.Regex.IsMatch(name??"",
                    @"\A추가 즐겨찾기 [0-9]+개 표시\z");
        }

        static bool IsProductChoice(string name,int role,int state,Rectangle bounds,
            Rectangle window,bool expanded)
        {
            if(expanded && (role==12 || role==43 || role==34))role=37;
            return IsStarCraftProductTab(name,role,state,bounds,window);
        }
        static void CollectStarCraftProductTabs(IAccessible owner,object child,
            int depth,Rectangle window,List<BattleNetProductTab> matches,
            HashSet<object> proxies,Stopwatch timer,ref int nodes,bool includePlayButtons=false,bool expanded=false,int documents=0)
        {
            if(++nodes>3000||depth>64||timer.ElapsedMilliseconds>4000)
                throw new IOException("Battle.net 제품 탐색 범위 초과: depth="+depth+
                    ";nodes="+nodes+";elapsedMs="+timer.ElapsedMilliseconds);
            int nodeX,nodeY,nodeWidth,nodeHeight;
            try{owner.accLocation(out nodeX,out nodeY,out nodeWidth,out nodeHeight,child);}
            catch(COMException){return;}
            var nodeBounds=new Rectangle(nodeX,nodeY,nodeWidth,nodeHeight);
            // Product controls may move with favorites, window size or layout.
            // Only prune nodes outside this pinned window, not fixed bands.
            if(!nodeBounds.IsEmpty&&!nodeBounds.IntersectsWith(window))return;
            int role=Convert.ToInt32(owner.get_accRole(child));
            // The outer document hosts native product controls. Nested web
            // documents host store/news content and cannot own product tabs
            // or the launch button. Do not traverse their remote subtrees.
            if(role==15&&++documents>1)return;
            bool relevant=role==37 || role==43 || expanded && (role==12 || role==34);
            if(relevant)
            {
                string name=owner.get_accName(child)??"";
                int state=Convert.ToInt32(owner.get_accState(child));
                bool play=includePlayButtons && IsQualifiedStarCraftPlayButton(name,role,state,nodeBounds,window);
                bool overflow=!includePlayButtons && !expanded && IsFavoritesOverflow(name,role,state,nodeBounds,window);
                if(play || overflow || IsProductChoice(name,role,state,nodeBounds,window,expanded))
                    matches.Add(new BattleNetProductTab { Owner=owner,Child=child,Bounds=nodeBounds,
                        State=state,PlayButton=play,Overflow=overflow });
            }
            if(!(child is int)||(int)child!=0)return;
            int count=owner.accChildCount;
            if(count<0||count>3000-nodes)
                throw new IOException("Battle.net 제품 트리가 변경되거나 너무 큽니다.");
            if(count==0)return;
            var children=new object[count];
            int obtained;
            if(AccessibleChildren(owner,0,count,children,out obtained)<0||
                obtained!=count)
                throw new IOException("Battle.net 제품 트리를 완전히 읽지 못했습니다.");
            foreach(object item in children)
            {
                // A completed product-tab list is the navigation scope. Check
                // every tab in that list (including duplicates), then avoid
                // unrelated friends/news controls elsewhere in the client.
                if(!includePlayButtons&&matches.Exists(x=>x.NavigationScoped))break;
                var accessible=item as IAccessible;
                if(accessible!=null)
                {
                    if(!proxies.Add(accessible))
                        throw new IOException("Battle.net 제품 트리에 중복 참조가 있습니다.");
                    CollectStarCraftProductTabs(accessible,0,depth+1,window,matches,
                        proxies,timer,ref nodes,includePlayButtons,expanded,documents);
                }
                else if(item is int&&(int)item>0)
                    CollectStarCraftProductTabs(owner,item,depth+1,window,matches,
                        proxies,timer,ref nodes,includePlayButtons,expanded,documents);
                else throw new IOException("Battle.net 제품 항목을 확인하지 못했습니다.");
            }
            if(!includePlayButtons&&role==60&&matches.Exists(x=>!x.Overflow))
                foreach(var match in matches)match.NavigationScoped=true;
        }

        static string ReadBattleNetSemanticPlayState(int pid,long started,IntPtr hwnd,
            string executable)
        {
            try
            {
                using(var dpi=new BattleNetPhysicalScope())
                    return ReadBattleNetSemanticPlayStatePhysical(pid,started,hwnd,executable);
            }
            catch(Exception){return "UNAVAILABLE";}
        }
        static string ReadBattleNetSemanticPlayStatePhysical(int pid,long started,IntPtr hwnd,
            string executable)
        {
            var proxies=new HashSet<object>();
            try
            {
                NativeWindowRect native;
                if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                    !GetWindowRect(hwnd,out native))return "UNAVAILABLE";
                var area=Rectangle.FromLTRB(native.Left,native.Top,native.Right,native.Bottom);
                Guid iid=new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
                object root;
                if(AccessibleObjectFromWindow(hwnd,0xFFFFFFFC,ref iid,out root)<0||
                    !(root is IAccessible))return "UNAVAILABLE";
                proxies.Add(root);
                var controls=new List<BattleNetProductTab>();
                int nodes=0;
                CollectStarCraftProductTabs((IAccessible)root,0,0,area,controls,
                    proxies,Stopwatch.StartNew(),ref nodes,true);
                var buttons=controls.FindAll(item=>item.PlayButton);
                // A qualified SC2 Play control identifies the current product.
                // A favorite tab's SELECTED state is not required for readiness.
                if(buttons.Count!=1)return "NOT_READY";
                var button=buttons[0];
                int x,y,width,height;
                button.Owner.accLocation(out x,out y,out width,out height,button.Child);
                NativeWindowRect after;
                if(new Rectangle(x,y,width,height)!=button.Bounds||
                    !IsQualifiedStarCraftPlayButton(button.Owner.get_accName(button.Child),
                        Convert.ToInt32(button.Owner.get_accRole(button.Child)),
                        Convert.ToInt32(button.Owner.get_accState(button.Child)),
                        button.Bounds,area)||
                    !IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                    !GetWindowRect(hwnd,out after)||
                    Rectangle.FromLTRB(after.Left,after.Top,after.Right,after.Bottom)!=area)
                    return "NOT_READY";
                // This is a read of the pinned client's current controls, not
                // desktop pixels and not keyboard/mouse input. Foreground
                // changes during OCR cannot invalidate or redirect this read.
                return "PLAY";
            }
            catch(Exception){return "UNAVAILABLE";}
            finally
            {
                foreach(object proxy in proxies)
                    try{if(Marshal.IsComObject(proxy))Marshal.ReleaseComObject(proxy);}
                    catch(Exception){}
            }
        }

        static string SelectStarCraftProductOnce(int pid,long started,IntPtr hwnd,
            string executable,Stopwatch requestAge,bool expanded=false)
        {
            try
            {
                using(var dpi=new BattleNetPhysicalScope())
                    return SelectStarCraftProductOncePhysical(pid,started,hwnd,executable,requestAge,expanded);
            }
            catch(Exception){return "PHYSICAL_COORDINATES_UNAVAILABLE";}
        }
        static string SelectStarCraftProductOncePhysical(int pid,long started,IntPtr hwnd,
            string executable,Stopwatch requestAge,bool expanded=false)
        {
            var proxies=new HashSet<object>();
            bool dispatched=false;
            try
            {
                NativeWindowRect native;
                if(requestAge.ElapsedMilliseconds>=8000||
                    !IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                    !GetWindowRect(hwnd,out native))return "WINDOW_CHANGED";
                var area=Rectangle.FromLTRB(native.Left,native.Top,native.Right,native.Bottom);
                Guid iid=new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
                object root;
                if(AccessibleObjectFromWindow(hwnd,0xFFFFFFFC,ref iid,out root)<0||
                    !(root is IAccessible))return "ACCESSIBILITY_UNAVAILABLE";
                proxies.Add(root);
                var matches=new List<BattleNetProductTab>();
                int nodes=0;
                CollectStarCraftProductTabs((IAccessible)root,0,0,area,matches,
                    proxies,Stopwatch.StartNew(),ref nodes,false,expanded);
                if(matches.Exists(item=>!item.Overflow))matches.RemoveAll(item=>item.Overflow);
                if(matches.Count!=1)return "PRODUCT_TAB_COUNT_"+matches.Count;
                var target=matches[0];
                // Re-read the semantic control and its screen location at the
                // input boundary. A stale accessibility object is not a target.
                int x,y,width,height;
                target.Owner.accLocation(out x,out y,out width,out height,target.Child);
                var current=new Rectangle(x,y,width,height);
                NativeWindowRect after;
                if(current!=target.Bounds||!GetWindowRect(hwnd,out after)||
                    Rectangle.FromLTRB(after.Left,after.Top,after.Right,after.Bottom)!=area||
                    !(target.Overflow?
                        IsFavoritesOverflow(target.Owner.get_accName(target.Child),Convert.ToInt32(target.Owner.get_accRole(target.Child)),
                            Convert.ToInt32(target.Owner.get_accState(target.Child)),current,area):
                        IsProductChoice(target.Owner.get_accName(target.Child),Convert.ToInt32(target.Owner.get_accRole(target.Child)),
                            Convert.ToInt32(target.Owner.get_accState(target.Child)),current,area,expanded))||
                    String.IsNullOrWhiteSpace(target.Owner.get_accDefaultAction(target.Child))||
                    !IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                    (GetAsyncKeyState(1)&0x8000)!=0||
                    (GetAsyncKeyState(2)&0x8000)!=0||
                    (GetAsyncKeyState(4)&0x8000)!=0||

                    requestAge.ElapsedMilliseconds>=8000)
                    return "TARGET_CHANGED_OR_OCCLUDED";
                // No retry after this boundary, including a COM exception.
                dispatched=true;
                // This invokes the freshly validated control in the pinned
                // client. It sends no pointer or keyboard input; unrelated
                // foreground windows cannot receive or redirect this action.
                target.Owner.accDoDefaultAction(target.Child);
                return target.Overflow?"FAVORITES_OPEN_REQUESTED":"PRODUCT_NAVIGATION_REQUESTED";
            }
            catch(Exception error)
            {
                return (dispatched?"PRODUCT_NAVIGATION_UNCERTAIN_":"PRODUCT_READ_FAILED_")+
                    error.GetType().Name+";hresult="+error.HResult.ToString("X8")+";method="+(error.TargetSite==null?"unknown":error.TargetSite.Name)+(error is IOException?":"+error.Message:"");
            }
            finally
            {
                foreach(object proxy in proxies)
                    try{if(Marshal.IsComObject(proxy))Marshal.ReleaseComObject(proxy);}
                    catch(Exception){}
            }
        }

        // The native top navigation on the observed client is a three-tab list
        // in the outer document. Shop content never qualifies as this list.
        // Unknown layouts fail closed; no pixel-based click or generic Home link.
        sealed class BattleNetTopNavigation
        {
            internal readonly List<BattleNetProductTab> Tabs=new List<BattleNetProductTab>();
        }
        static readonly int[] BattleNetTopNavigationPath={14,20,20,20,33};
        internal static bool IsBattleNetTopTab(string name,int role,int state,
            Rectangle bounds,Rectangle window,int index)
        {
            if(index<0||index>2)return false;
            string[] ko={"홈","게임","샵"},en={"Home","Games","Shop"};
            return (String.Equals(name,ko[index],StringComparison.Ordinal)||
                String.Equals(name,en[index],StringComparison.OrdinalIgnoreCase))&&
                role==37&&(state&(1|0x8000|0x10000))==0&&(state&0x200000)!=0&&
                bounds.Width>=16&&bounds.Height>=16&&window.Contains(bounds);
        }
        internal static bool CanRecoverBattleNetShop(string result)
        {
            return result=="PRODUCT_TAB_COUNT_0"||
                result!=null&&result.StartsWith("PRODUCT_READ_FAILED_",StringComparison.Ordinal)&&
                (result.EndsWith(";hresult=80070057;method=accLocation",StringComparison.Ordinal)||
                 result.EndsWith(";hresult=80070057;method=get_accRole",StringComparison.Ordinal));
        }
        static BattleNetProductTab ReadBattleNetTopTab(IAccessible owner,object child,
            Rectangle window,int index)
        {
            int role=Convert.ToInt32(owner.get_accRole(child));
            string name=owner.get_accName(child)??"";
            int state=Convert.ToInt32(owner.get_accState(child));
            int x,y,w,h;owner.accLocation(out x,out y,out w,out h,child);
            var bounds=new Rectangle(x,y,w,h);
            if(!IsBattleNetTopTab(name,role,state,bounds,window,index)||
                String.IsNullOrWhiteSpace(owner.get_accDefaultAction(child)))return null;
            return new BattleNetProductTab{Owner=owner,Child=child,Bounds=bounds,State=state};
        }
        static void CollectBattleNetTopNavigation(IAccessible owner,object child,int depth,
            int level,Rectangle window,List<BattleNetTopNavigation> groups,
            HashSet<object> proxies,Stopwatch timer,ref int nodes)
        {
            if(++nodes>3000||depth>64||timer.ElapsedMilliseconds>4000)
                throw new IOException("Battle.net 상단 탐색 범위를 초과했습니다.");
            int role=Convert.ToInt32(owner.get_accRole(child));
            if(level<0)
            {
                if(role==15)level=0;
                else if(role!=16)return;
            }
            else
            {
                if(level>=BattleNetTopNavigationPath.Length||
                    role!=BattleNetTopNavigationPath[level])return;
                level++;
            }
            if(!(child is int)||(int)child!=0)return;
            int count=owner.accChildCount;
            if(count<0||count>3000-nodes)throw new IOException("Battle.net 상단 목록이 변경되었습니다.");
            if(count==0)return;
            if(level==BattleNetTopNavigationPath.Length&&count!=3)return;
            var children=new object[count];int obtained;
            if(AccessibleChildren(owner,0,count,children,out obtained)<0||obtained!=count)
                throw new IOException("Battle.net 상단 목록을 완전히 읽지 못했습니다.");
            if(level==BattleNetTopNavigationPath.Length)
            {
                var group=new BattleNetTopNavigation();
                for(int i=0;i<count;i++)
                {
                    if(++nodes>3000||timer.ElapsedMilliseconds>4000)
                        throw new IOException("Battle.net 상단 탐색 범위를 초과했습니다.");
                    var ac=children[i] as IAccessible;
                    IAccessible tabOwner=owner;object tabChild=children[i];
                    if(ac!=null)
                    {
                        if(!proxies.Add(ac))throw new IOException("Battle.net 상단 중복 참조");
                        tabOwner=ac;tabChild=0;
                    }
                    else if(!(tabChild is int)||(int)tabChild<=0)
                        throw new IOException("Battle.net 상단 항목을 확인하지 못했습니다.");
                    var tab=ReadBattleNetTopTab(tabOwner,tabChild,window,i);
                    if(tab==null)return;
                    group.Tabs.Add(tab);
                }
                if(group.Tabs[0].Bounds.Right>group.Tabs[1].Bounds.Left+2||
                    group.Tabs[1].Bounds.Right>group.Tabs[2].Bounds.Left+2||
                    Math.Abs(group.Tabs[0].Bounds.Top-group.Tabs[1].Bounds.Top)>2||
                    Math.Abs(group.Tabs[1].Bounds.Top-group.Tabs[2].Bounds.Top)>2)return;
                groups.Add(group);return;
            }
            foreach(var item in children)
            {
                var ac=item as IAccessible;
                if(ac!=null)
                {
                    if(!proxies.Add(ac))throw new IOException("Battle.net 상단 중복 참조");
                    CollectBattleNetTopNavigation(ac,0,depth+1,level,window,groups,proxies,timer,ref nodes);
                }
                else if(item is int&&(int)item>0)
                    CollectBattleNetTopNavigation(owner,item,depth+1,level,window,groups,proxies,timer,ref nodes);
                else throw new IOException("Battle.net 상단 항목을 확인하지 못했습니다.");
            }
        }
        static string ObserveOrSelectBattleNetShopHome(int pid,long started,IntPtr hwnd,
            string executable,Stopwatch requestAge,bool select)
        {
            bool dispatched=false;var proxies=new HashSet<object>();
            try
            {
                using(var dpi=new BattleNetPhysicalScope())
                {
                    NativeWindowRect native;
                    if(requestAge.ElapsedMilliseconds>=7500||
                        !IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                        !GetWindowRect(hwnd,out native))return "SHOP_HOME_WINDOW_CHANGED";
                    var area=Rectangle.FromLTRB(native.Left,native.Top,native.Right,native.Bottom);
                    Guid iid=new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");object root;
                    if(AccessibleObjectFromWindow(hwnd,0xFFFFFFFC,ref iid,out root)<0||
                        !(root is IAccessible))return "SHOP_HOME_ACCESSIBILITY_UNAVAILABLE";
                    proxies.Add(root);int nodes=0;
                    var groups=new List<BattleNetTopNavigation>();
                    CollectBattleNetTopNavigation((IAccessible)root,0,0,-1,area,groups,
                        proxies,Stopwatch.StartNew(),ref nodes);
                    if(groups.Count!=1)return "SHOP_HOME_NOT_APPLICABLE";
                    var tabs=groups[0].Tabs;
                    // Re-observe all three exact sibling controls before any action.
                    for(int i=0;i<3;i++)
                    {
                        var fresh=ReadBattleNetTopTab(tabs[i].Owner,tabs[i].Child,area,i);
                        if(fresh==null||fresh.Bounds!=tabs[i].Bounds||fresh.State!=tabs[i].State)
                            return "SHOP_HOME_TARGET_CHANGED";
                    }
                    NativeWindowRect after;
                    if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable)||
                        !GetWindowRect(hwnd,out after)||
                        Rectangle.FromLTRB(after.Left,after.Top,after.Right,after.Bottom)!=area||
                        requestAge.ElapsedMilliseconds>=7500)return "SHOP_HOME_WINDOW_CHANGED";
                    int selected=-1;
                    for(int i=0;i<3;i++)if((tabs[i].State&2)!=0)
                    {
                        if(selected>=0)return "SHOP_HOME_NOT_APPLICABLE";
                        selected=i;
                    }
                    if(selected==0)return "SHOP_HOME_SELECTED";
                    if(selected!=2)return "SHOP_HOME_NOT_APPLICABLE";
                    if(!select)return "SHOP_HOME_SHOP_SELECTED";
                    if((GetAsyncKeyState(1)&0x8000)!=0||(GetAsyncKeyState(2)&0x8000)!=0||
                        (GetAsyncKeyState(4)&0x8000)!=0||requestAge.ElapsedMilliseconds>=7500)
                        return "SHOP_HOME_TARGET_CHANGED";
                    dispatched=true;
                    tabs[0].Owner.accDoDefaultAction(tabs[0].Child);
                    return "SHOP_HOME_REQUESTED";
                }
            }
            catch(Exception error)
            {
                return (dispatched?"SHOP_HOME_UNCERTAIN_":"SHOP_HOME_READ_FAILED_")+
                    error.GetType().Name+";hresult="+error.HResult.ToString("X8");
            }
            finally
            {
                foreach(object proxy in proxies)
                    try{if(Marshal.IsComObject(proxy))Marshal.ReleaseComObject(proxy);}catch(Exception){}
            }
        }

        // The installed client's registered protocol was verified in r486/r487:
        // --uri="battlenet://S2" selects the product, without starting SC2.
        // Never execute registry-provided arguments or use a shell handler.
        internal static bool MatchesBattleNetProductProtocol(string executable,string command)
        {
            return !String.IsNullOrWhiteSpace(executable)&&Path.IsPathRooted(executable)&&
                String.Equals(command,"\""+executable+"\" --uri=\"%1\"",StringComparison.OrdinalIgnoreCase);
        }
        static ProcessStartInfo RegisteredBattleNetProductNavigation(string executable)
        {
            try
            {
                using(var key=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"battlenet\shell\open\command",false))
                {
                    if(key==null||!MatchesBattleNetProductProtocol(executable,key.GetValue("") as string))return null;
                }
                var start=BattleNet(executable);
                start.Arguments="--uri=\"battlenet://S2\"";
                return start;
            }
            catch(Exception error)
            {
                TraceCase20Launch("BattleNet product protocol unavailable: "+error.GetType().Name);
                return null;
            }
        }
        internal static bool CanRecoverBattleNetProductFocus(bool authorized,bool sameWindow,
            bool foreground,bool attempted,bool inputIdle)
        {return authorized&&sameWindow&&!foreground&&!attempted&&inputIdle;}

        static async Task ObservePreparedBattleNetProductAsync(string executable,int pid,long started,
            IntPtr hwnd,Action requireContext,Func<bool> gameAppeared)
        {
            var waiting=Stopwatch.StartNew();
            bool focusRecoveryAttempted=false;
            do
            {
                await Task.Delay(500);
                requireContext();
                if(gameAppeared())return;
                if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable))
                    throw new IOException("제품 화면 대기 중 Battle.net 세션이 변경되었습니다.");
                // Read first; a delayed navigation cannot cause another request.
                if(IsBattleNetPlayAvailable(executable,false))return;
                // r495: the verified client can lose foreground immediately
                // after its one product URI/tab request. A background MSAA
                // failure then kept all subsequent OCR observations blocked.
                // Only the explicit product preparation path reaches here.
                // Spend at most one idle-only foreground recovery on this
                // exact original window, never a second URI/tab/S2 request.
                if(CanRecoverBattleNetProductFocus(true,
                    IsPinnedBattleNetWindow(pid,started,hwnd,executable),
                    GetForegroundWindow()==hwnd,focusRecoveryAttempted,
                    CcmContinueNavigator.IdleForGameActivation()))
                {
                    requireContext();
                    if(gameAppeared())return;
                    if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable))
                        throw new IOException("제품 화면 복구 중 Battle.net 세션이 변경되었습니다.");
                    if(GetForegroundWindow()!=hwnd&&CcmContinueNavigator.IdleForGameActivation())
                    {
                        focusRecoveryAttempted=true;
                        bool activated=CcmContinueNavigator.TryAuthorizedForegroundWindow(hwnd,(uint)pid);
                        TraceCase20Launch("BattleNet product foreground recovery once;pid="+pid+";result="+activated);
                        if(activated)
                        {
                            await Task.Delay(180);
                            requireContext();
                            if(gameAppeared())return;
                            if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable))
                                throw new IOException("제품 화면 복구 후 Battle.net 세션이 변경되었습니다.");
                            if(IsBattleNetPlayAvailable(executable,false))return;
                        }
                    }
                }
            }while(waiting.ElapsedMilliseconds<30000);
            throw new IOException("스타크래프트 II 제품 화면에서 플레이 준비를 확인하지 못했습니다. Battle.net의 새 소식 팝업 또는 로그인 창을 닫고 업데이트가 끝났는지 확인해 주세요. 게임 실행 요청은 보내지 않았습니다.");
        }

        static async Task PrepareStarCraftProductPageAsync(string executable,
            Action requireContext,Func<bool> gameAppeared)
        {
            int pid=0,matches=0;
            long started=0;
            IntPtr hwnd=IntPtr.Zero;
            foreach(var process in Process.GetProcessesByName("Battle.net"))
                try
                {
                    if(!String.Equals(CcmDirectLaunch.ExecutablePath(process),executable,
                        StringComparison.OrdinalIgnoreCase)||
                        !HasVerifiedBattleNetWindow(process,executable))continue;
                    matches++;pid=process.Id;started=process.StartTime.ToUniversalTime().Ticks;
                    hwnd=process.MainWindowHandle;
                }
                catch(System.ComponentModel.Win32Exception){}
                catch(InvalidOperationException){}
                finally{process.Dispose();}
            if(matches!=1||!IsPinnedBattleNetWindow(pid,started,hwnd,executable))
                throw new IOException("Battle.net 제품 화면의 고유 창을 확인하지 못했습니다.");
            requireContext();
            if(gameAppeared())return;
            // Keep an already-ready SC2 product page. No tab action is needed.
            if(IsBattleNetPlayAvailable(executable,false))return;
            if(GetForegroundWindow()!=hwnd)
            {
                bool activated=CcmContinueNavigator.TryAuthorizedForegroundWindow(hwnd,(uint)pid);
                TraceCase20Launch("BattleNet product authorized activation pid="+pid+
                    " hwnd="+hwnd+" result="+activated);
                if(!activated)throw new IOException("Battle.net 제품 화면을 전면에서 확인하지 못했습니다.");
                await Task.Delay(180);
            }
            requireContext();
            if(gameAppeared())return;
            // The old background read could fail even though the correct
            // product was already open. Re-observe after verified activation.
            if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable))
                throw new IOException("Battle.net 제품 화면이 변경되었습니다.");
            if(IsBattleNetPlayAvailable(executable,false))
            {
                TraceCase20Launch("BattleNet product ready after activation; navigation skipped");
                return;
            }
            // Prefer a single explicit SC2 product URI on the exact registered
            // client, so broken MSAA trees and Shop/favorites layout changes
            // cannot redirect the navigation. Keep the legacy semantic route
            // for installations without this verified protocol association.
            var navigation=RegisteredBattleNetProductNavigation(executable);
            if(navigation!=null)
            {
                if(System.Threading.Interlocked.CompareExchange(ref battleNetProductTaskInFlight,1,0)!=0)
                    throw new IOException("이전 Battle.net 제품 탐색이 아직 끝나지 않았습니다.");
                try
                {
                    requireContext();
                    if(gameAppeared())return;
                    if(!IsPinnedBattleNetWindow(pid,started,hwnd,executable)||GetForegroundWindow()!=hwnd)
                        throw new IOException("Battle.net 제품 탐색 전 창이 변경되었습니다.");
                    TraceCase20Launch("BattleNet S2 product URI navigation requested once; not a game launch");
                    StartVerified(navigation);
                    await ObservePreparedBattleNetProductAsync(executable,pid,started,hwnd,requireContext,gameAppeared);
                    return;
                }
                finally{System.Threading.Interlocked.Exchange(ref battleNetProductTaskInFlight,0);}
            }
            // Read and invoke the semantic tab off the Hangar's UI thread.
            // A provider timeout cannot cause another navigation or SSO request.
            if(System.Threading.Interlocked.CompareExchange(
                ref battleNetProductTaskInFlight,1,0)!=0)
                throw new IOException("이전 Battle.net 제품 탐색이 아직 끝나지 않아 중복 요청을 보내지 않았습니다.");
            var requestAge=Stopwatch.StartNew();
            var selection=Task.Run(async ()=>{
                try
                {
                    string selected;
                    bool shopRecoveryAttempted=false;
                    do
                    {
                        selected=SelectStarCraftProductOnce(pid,started,hwnd,executable,requestAge);
                        if(!shopRecoveryAttempted&&CanRecoverBattleNetShop(selected)&&
                            requestAge.ElapsedMilliseconds<7500)
                        {
                            shopRecoveryAttempted=true;
                            string home=ObserveOrSelectBattleNetShopHome(pid,started,hwnd,
                                executable,requestAge,true);
                            TraceCase20Launch("BattleNet shop home recovery outcome="+home);
                            if(home=="SHOP_HOME_REQUESTED")
                            {
                                do
                                {
                                    await Task.Delay(180);
                                    home=ObserveOrSelectBattleNetShopHome(pid,started,hwnd,
                                        executable,requestAge,false);
                                }while(home!="SHOP_HOME_SELECTED"&&requestAge.ElapsedMilliseconds<7500&&
                                    (home=="SHOP_HOME_SHOP_SELECTED"||home=="SHOP_HOME_NOT_APPLICABLE"||
                                     home.StartsWith("SHOP_HOME_READ_FAILED_",StringComparison.Ordinal)));
                                TraceCase20Launch("BattleNet shop home observation outcome="+home);
                                if(home!="SHOP_HOME_SELECTED")return home;
                                // A verified new Home page permits a fresh product read,
                                // never another Home action or an unqualified Play request.
                                selected="PRODUCT_TAB_COUNT_0";
                                continue;
                            }
                            if(home!="SHOP_HOME_NOT_APPLICABLE"&&home!="SHOP_HOME_SELECTED")return home;
                        }
                        if(selected=="PRODUCT_TAB_COUNT_0"&&requestAge.ElapsedMilliseconds<7500)
                            await Task.Delay(180);
                        else break;
                    }while(requestAge.ElapsedMilliseconds<7500);
                    if(selected=="FAVORITES_OPEN_REQUESTED")
                    {
                        do
                        {
                            await Task.Delay(180);
                            selected=SelectStarCraftProductOnce(pid,started,hwnd,executable,requestAge,true);
                        }while(selected=="PRODUCT_TAB_COUNT_0" && requestAge.ElapsedMilliseconds<7500);
                    }
                    TraceCase20Launch("BattleNet product worker completed outcome="+selected);
                    return selected;
                }
                finally{System.Threading.Interlocked.Exchange(ref battleNetProductTaskInFlight,0);}
            });
            if(await Task.WhenAny(selection,Task.Delay(8000))!=selection)
            {
                // The worker checks the same deadline immediately before input
                // and retains the gate until completion. No delayed click or
                // new request is allowed to race a timed-out accessibility read.
                throw new IOException("Battle.net 제품 화면 응답이 지연되어 실행 요청을 보내지 않았습니다.");
            }
            string outcome=await selection;
            TraceCase20Launch("BattleNet product navigation outcome="+outcome+
                " pid="+pid+" hwnd="+hwnd);
            if(outcome!="PRODUCT_NAVIGATION_REQUESTED")
                throw new IOException("스타크래프트 II 제품 탭을 선택하지 못했습니다. Battle.net 홈에서 스타크래프트 II 제품 화면을 확인한 뒤 다시 시도해 주세요: "+outcome);
            await ObservePreparedBattleNetProductAsync(executable,pid,started,hwnd,requireContext,gameAppeared);
        }
    }
}
