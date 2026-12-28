using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;

namespace CampaignHangar
{
    // Separate from installation, version pins, site updates, and read-only
    // progress observation: a mode never rewrites campaign metadata.
    public static class CampaignApplyMode
    {
        public const string Ccm = "ccm";
        // Keep the deployed value "ccm" bound to the old Hangar-compatible
        // path. The new upstream/full CCM engine has its own durable value.
        public const string CcmFull = "ccm-full";
        public const string Conflict = "collision";
        public const string ConflictBank = "collision-bank";

        // These choices govern CCM campaign transitions ONLY. Dedicated
        // ZIP/Launcher/SC2Map flows keep their independent install engine.
        public static bool ForCcm(Campaign item)
        {
            if (item == null || item.kind == "dedicated" || item.kind == "external" ||
                item.kind == "resource" || item.slot == "external")
                return false;
            return item.slot == "wol" || item.slot == "hots" ||
                item.slot == "lotv" || item.slot == "nco";
        }

        public static bool Valid(string value)
        {
            return value == Ccm || value == CcmFull || value == Conflict || value == ConflictBank;
        }
        public static bool ValidGlobalOrCampaignOverride(string value)
        {
            return value == Ccm || value == Conflict || value == ConflictBank;
        }
        public static string Name(string value)
        {
            switch (value)
            {
                case Ccm: return "CCM+격납고 호환";
                case CcmFull: return "CCM 방식";
                case ConflictBank: return "모드 및 맵 뱅크 충돌방지 방식";
                default: return "모드 및 맵 충돌방지 방식";
            }
        }
        public static string Explain(string value)
        {
            switch (value)
            {
                case Ccm:
                    return "기존 배포판의 CCM+격납고 호환 적용 방식입니다. 기존 적용·버전·복구 흐름을 그대로 유지합니다. " +
                        "원본 CCM처럼 공용 Mods를 사용하므로 모드가 서로 충돌할 수 있으며, Bank 자동 원위치 복원은 수행하지 않습니다.";
                case CcmFull:
                    return "선택한 캠페인의 맵과 동봉 모드를 CCM 방식으로 적용합니다. 전체 설정은 이후 적용·재적용의 기본값이며 기존 캠페인의 게임 파일과 적용 이력을 일괄 전환하지 않습니다. " +
                        "캠페인별 커스텀 변경에서 선택하면 해당 계열만 CCM 방식으로 설정됩니다. " +
                        "뱅크 백업·이동·복원을 하지 않는 파일 적용 방식입니다.";
                case ConflictBank:
                    return "기존 모드·맵 충돌방지와 연결된 뱅크의 전환·백업을 함께 적용합니다. " +
                        "진행 데이터가 겹치는 특정 캠페인에 권장합니다. 전체 방식으로 선택하면 모든 캠페인에 적용됩니다.";
                default:
                    return "지금까지 사용하던 격납고 기본 적용 방식입니다. " +
                        "모드와 맵의 이전 내용을 보관하고 새 캠페인으로 전환합니다.";
            }
        }
        public static string ExplainFamily(string value)
        {
            switch(value)
            {
                case CcmFull:
                    return "선택한 계열에 원본 CCM 방식을 적용합니다. 이 계열은 CCM 방식으로 고정됩니다.";
                case Ccm:
                    return "기존 배포판의 CCM+격납고 호환 방식입니다. 기존 적용·버전·복구 흐름을 유지합니다.";
                case ConflictBank:
                    return "연결된 Bank도 함께 백업·전환합니다. 진행 데이터가 겹치는 캠페인에 권장합니다.";
                default:
                    return "기존 격납고 기본 방식입니다. 이전 모드·맵을 보관하고 새 캠페인 적용 시 교체합니다.";
            }
        }
    }
    public sealed class CampaignApplyModePreference
    {
        public string global { get; set; }
        // Exactly one editing scope is active: all CCM campaigns or the four
        // independently configurable campaign families.
        public string selectionMode { get; set; }
        public bool globalChosen { get; set; }
        public Dictionary<string, string> campaigns { get; set; }
        public Dictionary<string, string> slots { get; set; }
        public Dictionary<string, bool> ccmLockedSlots { get; set; }
        internal MoveJournalWriter.JournalProof predecessor;
        public CampaignApplyModePreference()
        {
            global = CampaignApplyMode.Conflict;
            selectionMode = "all";
            campaigns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ccmLockedSlots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }
    }
    public sealed class CampaignApplyModeStore
    {
        readonly string path;
        public CampaignApplyModeStore(string profile)
        {
            path = Path.Combine(profile, "campaign-apply-modes.json");
        }
        public CampaignApplyModePreference Load()
        {
            MoveJournalWriter.JournalProof proof;
            var pref=Library.ReadBoundJson<CampaignApplyModePreference>(path,16L*1024*1024,out proof);
            if (pref == null) pref = new CampaignApplyModePreference();
            pref.predecessor=proof;
            if (!CampaignApplyMode.Valid(pref.global))
                pref.global = CampaignApplyMode.Conflict;
            if (pref.selectionMode != "all" && pref.selectionMode != "custom")
                pref.selectionMode = "all";
            if (pref.campaigns == null)
                pref.campaigns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            pref.campaigns = pref.campaigns.Where(x => CampaignApplyMode.ValidGlobalOrCampaignOverride(x.Value))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            if (pref.slots == null) pref.slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            pref.slots = pref.slots.Where(x => ValidSlot(x.Key) && CampaignApplyMode.Valid(x.Value))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
            if (pref.ccmLockedSlots == null)
                pref.ccmLockedSlots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            pref.ccmLockedSlots = pref.ccmLockedSlots.Where(x => ValidSlot(x.Key) && x.Value &&
                pref.slots.ContainsKey(x.Key) && pref.slots[x.Key] == CampaignApplyMode.CcmFull)
                .ToDictionary(x => x.Key, x => true, StringComparer.OrdinalIgnoreCase);
            return pref;
        }
        void Save(CampaignApplyModePreference pref)
        {
            pref.predecessor=ResetOwnedArtifact.WriteBoundJson(path,pref,"apply-mode",pref.predecessor);
        }
        public string Global { get { return Load().global; } }
        public string SelectionMode { get { return Load().selectionMode; } }
        public bool IsCustomMode { get { return SelectionMode == "custom"; } }
        // Legacy profiles only stored the effective default, not an affirmative
        // choice. Do not confuse a default with the player's first-run selection.
        public bool HasChosenGlobal { get { return Load().globalChosen; } }
        public string Resolve(string id)
        {
            var pref = Load();
            if (pref.selectionMode != "custom") return pref.global;
            string chosen;
            return !String.IsNullOrWhiteSpace(id) && pref.campaigns.TryGetValue(id, out chosen)
                ? chosen : pref.global;
        }
        static bool ValidSlot(string slot)
        {
            return slot == "wol" || slot == "hots" || slot == "lotv" || slot == "nco";
        }
        public string Resolve(Campaign item)
        {
            return ResolvePreference(Load(),item);
        }
        // The exact same resolver is used by the persisted application and
        // by the exhaustive, side-effect-free QA matrix. Never let an
        // independent test-only imitation mask a real priority regression.
        internal static string ResolvePreference(CampaignApplyModePreference pref,Campaign item)
        {
            if(pref==null)throw new ArgumentNullException("pref");
            if (item == null) return pref.global;
            if (pref.selectionMode != "custom") return pref.global;
            string familyMode;
            if (!ValidSlot(item.slot) || !pref.slots.TryGetValue(item.slot, out familyMode))
                familyMode = pref.global;
            // Full CCM is an explicit family-wide lock, including inherited
            // global Full CCM. No right-click selection may bypass it.
            if (familyMode == CampaignApplyMode.CcmFull) return familyMode;
            string chosen;
            // Otherwise the user's per-campaign right-click choice overrides
            // the family default. A stored family choice must not mask it.
            if (!String.IsNullOrWhiteSpace(item.id) && pref.campaigns.TryGetValue(item.id, out chosen))
                return chosen;
            return familyMode;
        }
        public string ResolveSlot(string slot)
        {
            if (!ValidSlot(slot)) throw new InvalidDataException("지원하지 않는 캠페인 슬롯입니다.");
            return ResolveSlotPreference(Load(),slot);
        }
        internal static string ResolveSlotPreference(CampaignApplyModePreference pref,string slot)
        {
            if(pref==null)throw new ArgumentNullException("pref");
            if (!ValidSlot(slot)) throw new InvalidDataException("지원하지 않는 캠페인 슬롯입니다.");
            string mode;
            if (pref.selectionMode != "custom") return pref.global;
            return pref.slots.TryGetValue(slot, out mode) ? mode : pref.global;
        }
        public string StoredSlotMode(string slot)
        {
            if(!ValidSlot(slot))throw new InvalidDataException("지원하지 않는 캠페인 슬롯입니다.");
            var pref=Load();string mode;
            return pref.slots.TryGetValue(slot,out mode)?mode:pref.global;
        }
        public string[] CcmDependencyCampaignIds(IEnumerable<Campaign> campaigns, Campaign selected)
        {
            return CcmDependencyCampaignIdsPreference(Load(),campaigns,selected);
        }
        internal static string[] CcmDependencyCampaignIdsPreference(
            CampaignApplyModePreference pref,IEnumerable<Campaign> campaigns,Campaign selected)
        {
            // A global mode is a default for the next explicit application,
            // including reapplying an existing campaign. It is never a queue
            // of every installed package. Only the chosen package participates.
            return selected!=null&&CampaignApplyMode.ForCcm(selected)&&
                !String.IsNullOrWhiteSpace(selected.id)?new[]{selected.id}:new string[0];
        }
        public bool IsSlotLocked(string slot)
        {
            return IsSlotLockedPreference(Load(),slot);
        }
        internal static bool IsSlotLockedPreference(CampaignApplyModePreference pref,string slot)
        {
            if(pref==null)throw new ArgumentNullException("pref");
            if(!ValidSlot(slot))return false;
            string effective=ResolveSlotPreference(pref,slot);
            // A custom family inheriting the Full-CCM fallback is still Full CCM.
            // The lock belongs to the effective mode, not only explicit slots.
            return effective==CampaignApplyMode.CcmFull;
        }
        public bool IsSlotOverride(string slot)
        {
            return ValidSlot(slot) && Load().slots.ContainsKey(slot);
        }
        public bool IsOverride(string id)
        {
            var pref=Load();
            return pref.selectionMode=="custom" && !String.IsNullOrWhiteSpace(id) &&
                pref.campaigns.ContainsKey(id);
        }
        public bool IsOverride(Campaign item)
        {
            return IsCustomMode && item != null &&
                ((ValidSlot(item.slot) && IsSlotOverride(item.slot)) || IsOverride(item.id));
        }
        public void SetConfiguration(string selectionMode,string global,
            IDictionary<string,string> slots,IDictionary<string,bool> slotCustomized)
        {
            if(selectionMode!="all"&&selectionMode!="custom")
                throw new InvalidDataException("모드 설정 범위를 선택하세요.");
            if(!CampaignApplyMode.Valid(global))
                throw new InvalidDataException("지원하지 않는 전체 모드 적용 방식입니다.");
            var pref=Load();
            if(selectionMode=="all")
            {
                pref.selectionMode="all";
                pref.global=global;
                pref.globalChosen=true;
                if(global==CampaignApplyMode.CcmFull)
                {
                    pref.campaigns.Clear();
                    pref.slots.Clear();
                    pref.ccmLockedSlots.Clear();
                }
            }
            else
            {
                pref.selectionMode="custom";
                // Moving out of a global Full CCM configuration carries its
                // effective mode into all four independent family slots.
                if(pref.global==CampaignApplyMode.CcmFull)
                {
                    foreach(string slot in new[]{"wol","hots","lotv","nco"})
                    {
                        if(!pref.slots.ContainsKey(slot))pref.slots[slot]=CampaignApplyMode.CcmFull;
                        pref.ccmLockedSlots[slot]=true;
                    }
                }
                foreach(string slot in new[]{"wol","hots","lotv","nco"})
                {
                    bool customized=slotCustomized!=null&&slotCustomized.ContainsKey(slot)&&slotCustomized[slot];
                    if(!customized)
                    {
                        pref.slots.Remove(slot);pref.ccmLockedSlots.Remove(slot);continue;
                    }
                    string mode;
                    if(slots==null||!slots.TryGetValue(slot,out mode)||!CampaignApplyMode.Valid(mode))
                        throw new InvalidDataException("캠페인 계열의 적용 방식을 확인할 수 없습니다: "+slot);
                    pref.slots[slot]=mode;
                    if(mode==CampaignApplyMode.CcmFull)pref.ccmLockedSlots[slot]=true;
                    else pref.ccmLockedSlots.Remove(slot);
                }
            }
            Save(pref);
        }
        public void SetSelectionMode(string mode)
        {
            if(mode!="all"&&mode!="custom")
                throw new InvalidDataException("모드 설정 범위를 선택하세요.");
            var pref=Load();
            if(mode=="custom" && pref.global==CampaignApplyMode.CcmFull)
            {
                // Leaving global Full CCM opens the custom scope with all four
                // families initially set to Full CCM. Each can then be changed
                // independently in the dedicated one-screen family dialog.
                foreach(string slot in new[]{"wol","hots","lotv","nco"})
                {
                    if(!pref.slots.ContainsKey(slot))pref.slots[slot]=CampaignApplyMode.CcmFull;
                    if(pref.slots[slot]==CampaignApplyMode.CcmFull)pref.ccmLockedSlots[slot]=true;
                }
            }
            pref.selectionMode=mode;
            Save(pref);
        }
        public void SetGlobal(string mode)
        {
            if (!CampaignApplyMode.Valid(mode))
                throw new InvalidDataException("지원하지 않는 전체 모드 적용 방식입니다.");
            var pref = Load();
            pref.global = mode;
            pref.selectionMode = "all";
            pref.globalChosen = true;
            if (mode == CampaignApplyMode.CcmFull)
            {
                // One atomic preference update: old per-campaign and family
                // overrides must not survive the user's explicit global reset.
                // No installed game/Bank files are touched here.
                pref.campaigns.Clear();
                pref.slots.Clear();
                pref.ccmLockedSlots.Clear();
            }
            Save(pref);
        }
        public void SetCampaign(string id, string mode)
        {
            if (String.IsNullOrWhiteSpace(id) || id.Length > 128 ||
                id.Any(x => !(Char.IsLetterOrDigit(x) || x == '-' || x == '_')))
                throw new InvalidDataException("올바른 캠페인을 선택하세요.");
            if (mode != null && !CampaignApplyMode.ValidGlobalOrCampaignOverride(mode))
                throw new InvalidDataException("잘못된 캠페인 적용 방식입니다.");
            var pref = Load();
            if (pref.selectionMode != "custom" && pref.global == CampaignApplyMode.CcmFull)
                throw new InvalidOperationException("전체 CCM 방식이 적용된 동안에는 캠페인별 적용 방식을 변경할 수 없습니다.");
            if (mode == null) pref.campaigns.Remove(id);
            else pref.campaigns[id] = mode;
            Save(pref);
        }
        // Explicit context-menu choice: enter custom scope without reviving
        // dormant overrides that would change unrelated effective modes.
        public void SetCampaignFromMenu(Campaign item,string mode)
        {
            if(item==null||!CampaignApplyMode.ForCcm(item)||String.IsNullOrWhiteSpace(item.id)||
                item.id.Length>128||item.id.Any(x=>!(Char.IsLetterOrDigit(x)||x=='-'||x=='_')))
                throw new InvalidDataException("올바른 캠페인을 선택하세요.");
            if(mode!=null&&!CampaignApplyMode.ValidGlobalOrCampaignOverride(mode))
                throw new InvalidDataException("잘못된 캠페인 적용 방식입니다.");
            var pref=Load();
            if(IsSlotLockedPreference(pref,item.slot))
                throw new InvalidOperationException("CCM 방식으로 고정된 계열은 계열별 설정에서 먼저 변경하세요.");
            if(pref.selectionMode=="custom")
            {
                if(mode==null)pref.campaigns.Remove(item.id);
                else pref.campaigns[item.id]=mode;
                Save(pref);return;
            }
            if(mode==null||mode==pref.global)return;
            // Preserve inactive settings before replacing the preference view.
            // Backup failure prevents the configuration write.
            Library.WriteBoundJson(path+".before-individual-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")+
                "-"+Guid.NewGuid().ToString("N")+".json",pref,null);
            pref.selectionMode="custom";
            pref.campaigns.Clear();pref.slots.Clear();pref.ccmLockedSlots.Clear();
            pref.campaigns[item.id]=mode;
            Save(pref);
        }
        // A failed installation may offer a one-package CCM-compatible
        // retry. This must never silently change the mode of every package
        // in the same WoL/HotS/LotV/Nova family. Nor may an "all" -> "custom"
        // transition reactivate previously dormant slot/package overrides
        // and change other campaigns behind the user's back.
        static string SingleRecoveryBlockReason(CampaignApplyModePreference pref, Campaign item)
        {
            if(item==null || !CampaignApplyMode.ForCcm(item) ||
                String.IsNullOrWhiteSpace(item.id) || item.id.Length>128 ||
                item.id.Any(x=>!(Char.IsLetterOrDigit(x)||x=='-'||x=='_')))
                return "복구할 CCM 캠페인의 ID를 확인할 수 없습니다.";
            if(pref.selectionMode=="all"&&pref.global==CampaignApplyMode.CcmFull)
                return "전체 Full CCM이 적용 중이므로 개별 복구 방식을 저장할 수 없습니다.";
            if(pref.selectionMode=="all"&&(pref.slots.Count>0||pref.campaigns.Count>0))
                return "전체 적용 설정에 보관된 계열별·캠페인별 설정이 있어, 자동으로 개별 설정으로 전환하면 다른 캠페인의 방식도 바뀔 수 있습니다. 설정에서 적용 범위를 직접 선택해 주세요.";
            if(ResolvePreference(pref,item)==CampaignApplyMode.CcmFull)
                return "이 계열은 Full CCM으로 잠겨 있어 개별 CCM 복구 방식을 덮어쓸 수 없습니다.";
            return null;
        }
        public string SingleCampaignRecoveryBlockReason(Campaign item)
        {
            return SingleRecoveryBlockReason(Load(),item);
        }
        public void SetSingleCampaignRecovery(Campaign item)
        {
            var pref=Load();
            string blocked=SingleRecoveryBlockReason(pref,item);
            if(blocked!=null)throw new InvalidOperationException(blocked);
            // One atomic preference write instead of SetSelectionMode followed
            // by SetSlotMode. All unrelated effective modes remain unchanged.
            pref.selectionMode="custom";
            pref.campaigns[item.id]=CampaignApplyMode.Ccm;
            Save(pref);
        }
        public void SetSlotMode(string slot, string mode)
        {
            if (!ValidSlot(slot)) throw new InvalidDataException("지원하지 않는 캠페인 슬롯입니다.");
            if (!CampaignApplyMode.Valid(mode)) throw new InvalidDataException("잘못된 캠페인 적용 방식입니다.");
            var pref = Load();
            if (pref.selectionMode != "custom" && pref.global == CampaignApplyMode.CcmFull)
                throw new InvalidOperationException("전체 CCM 방식이 적용된 동안에는 계열별 커스텀 적용 방식을 변경할 수 없습니다.");
            pref.slots[slot] = mode;
            if (mode == CampaignApplyMode.CcmFull) pref.ccmLockedSlots[slot] = true;
            else pref.ccmLockedSlots.Remove(slot);
            Save(pref);
        }
    }
    // A real accessible, keyboard-usable button, not just a decorative panel.
    // The existing RadioButton state is retained invisibly for old fixtures,
    // preference persistence, and independent campaign-mode compatibility.
    internal sealed class ApplyModeCard : Control
    {
        readonly string title, description, marker;
        // Match the main command deck's compact typography; avoid a second
        // oversized, poster-like hierarchy inside every utility dialog.
        readonly Font headingFont = new Font("맑은 고딕", 11.1f, FontStyle.Bold);
        readonly Font detailFont = new Font("맑은 고딕", 9.2f);
        readonly Font markerFont = new Font("맑은 고딕", 8.7f, FontStyle.Bold);
        readonly Font indexFont = new Font("Consolas", 10f, FontStyle.Bold);
        bool chosen, hovered;
        public event EventHandler Activated;
        public bool Chosen { get { return chosen; } set { if(chosen==value)return;chosen=value;Invalidate(); } }
        public ApplyModeCard(string name,string detail,string tag)
        {
            title=name;description=detail;marker=tag;
            Text=name;AccessibleName=name;AccessibleDescription=detail;
            AccessibleRole=AccessibleRole.PushButton;TabStop=true;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|
                ControlStyles.SupportsTransparentBackColor|ControlStyles.Selectable,true);
            Cursor=Cursors.Hand;BackColor=Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e){hovered=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hovered=false;Invalidate();base.OnMouseLeave(e);}
        protected override bool IsInputKey(Keys keyData){
            return keyData==Keys.Enter||keyData==Keys.Space||base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e){
            if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space){
                e.Handled=true;e.SuppressKeyPress=true;OnClick(EventArgs.Empty);return;
            }
            base.OnKeyDown(e);
        }
        protected override void OnClick(EventArgs e){base.OnClick(e);if(Activated!=null)Activated(this,EventArgs.Empty);}
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r=new Rectangle(1,1,Math.Max(1,Width-3),Math.Max(1,Height-4));
            int cut=9;
            using(var path=new System.Drawing.Drawing2D.GraphicsPath())
            using(var fill=new System.Drawing.Drawing2D.LinearGradientBrush(r,
                Color.FromArgb(chosen?230:hovered?220:207,GlassTheme.Surface),
                Color.FromArgb(chosen?219:hovered?212:198,GlassTheme.Field),
                System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
            {
                path.AddPolygon(new[]{new Point(r.Left,r.Top),new Point(r.Right-cut,r.Top),
                    new Point(r.Right,r.Top+cut),new Point(r.Right,r.Bottom),
                    new Point(r.Left+cut,r.Bottom),new Point(r.Left,r.Bottom-cut)});
                g.FillPath(fill,path);
                using(var line=new Pen(Color.FromArgb(chosen?89:hovered?59:32,
                    chosen?GlassTheme.Accent:GlassTheme.Muted),1))g.DrawPath(line,path);
            }
            if(chosen)
                using(var pen=new Pen(GlassTheme.Accent,4f))
                    g.DrawLine(pen,4,11,4,Math.Max(11,Height-16));
            else if(Focused)
                using(var pen=new Pen(GlassTheme.Muted,2f))
                    g.DrawLine(pen,4,11,4,Math.Max(11,Height-16));
            string tag=chosen?"선택됨":marker;
            TextRenderer.DrawText(g,tag,markerFont,
                new Rectangle(Math.Max(Width-126,240),14,103,26),
                chosen?GlassTheme.Accent:GlassTheme.Muted,
                TextFormatFlags.Right|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            string prefix=title=="CCM 방식"?"04":title.StartsWith("CCM")?"01":title.Contains("뱅크")?"03":"02";
            TextRenderer.DrawText(g,prefix,indexFont,new Rectangle(19,17,29,25),
                chosen?GlassTheme.Accent:GlassTheme.Muted,
                TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g,title,headingFont,
                new Rectangle(53,13,Math.Max(1,Width-182),33),
                GlassTheme.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|
                TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g,description,detailFont,
                new Rectangle(54,Math.Min(Height-55,52),Math.Max(1,Width-89),Math.Max(28,Height-69)),
                GlassTheme.Muted,TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|
                TextFormatFlags.TextBoxControl);
        }
        internal bool AllTextFits()
        {
            if(Width<520||Height<128)return false;
            Size needed=TextRenderer.MeasureText(description,detailFont,
                new Size(Math.Max(100,Width-89),int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|
                TextFormatFlags.NoPrefix);
            return needed.Height<=Height-69;
        }
        protected override void Dispose(bool disposing){
            if(disposing){headingFont.Dispose();detailFont.Dispose();markerFont.Dispose();indexFont.Dispose();}
            base.Dispose(disposing);
        }
    }
    internal sealed class CampaignApplyModeDialog : ThemeForm
    {
        readonly RadioButton[] choices;
        readonly RadioButton inherited;
        readonly ApplyModeCard[] cards;
        readonly string[] values;
        public string SelectedMode { get; private set; }
        public CampaignApplyModeDialog(string title, string selected, bool perCampaign,
            string globalMode = null, bool includeFullCcm = false,
            bool inheritedFromFamily = false)
        {
            // Full CCM is the FIRST choice in global and custom-family selectors.
            // The per-campaign right-click selector still has only legacy modes.
            values = includeFullCcm
                ? new[] { CampaignApplyMode.CcmFull, CampaignApplyMode.Ccm,
                    CampaignApplyMode.Conflict, CampaignApplyMode.ConflictBank }
                : new[] { CampaignApplyMode.Ccm, CampaignApplyMode.Conflict,
                    CampaignApplyMode.ConflictBank };
            cards = new ApplyModeCard[values.Length];
            Text=title;
            int available=Screen.PrimaryScreen==null?920:Screen.PrimaryScreen.WorkingArea.Height;
            ClientSize=new Size(850,Math.Min(perCampaign?846:780,Math.Max(perCampaign?635:570,available-100)));
            // Campaign right-click still excludes Full CCM; global and family
            // selectors expose four scrollable choices, Full CCM first.
            int comfortableMinimum=perCampaign?846:780;
            int availableMinimum=Math.Max(perCampaign?635:570,available-110);
            MinimumSize=new Size(820,Math.Min(comfortableMinimum,availableMinimum));
            StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,
                Padding=new Padding(24,17,24,16),BackColor=Color.Transparent,Margin=Padding.Empty};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,114));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,60));
            var introduction=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,
                BackColor=Color.Transparent,Margin=Padding.Empty};
            introduction.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            introduction.RowStyles.Add(new RowStyle(SizeType.Absolute,19));
            introduction.RowStyles.Add(new RowStyle(SizeType.Absolute,32));
            introduction.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            introduction.Controls.Add(new Label {Text=perCampaign?
                "04  /  환경 설정     ·     CAMPAIGN CONFIGURATION":
                "04  /  환경 설정     ·     TACTICAL CONFIGURATION",Dock=DockStyle.Fill,
                Font=new Font("Consolas",9,FontStyle.Bold),ForeColor=GlassTheme.Accent,
                BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,
                Margin=Padding.Empty},0,0);
            introduction.Controls.Add(new Label {Text="CCM 캠페인 적용 방식",Dock=DockStyle.Fill,
                Font=new Font("맑은 고딕",13.1f,FontStyle.Bold),ForeColor=GlassTheme.Text,
                BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,
                Margin=Padding.Empty},0,1);
            introduction.Controls.Add(new Label {
                Text=includeFullCcm?
                    (globalMode==null?
                        "이 계열의 적용 방식만 변경합니다. 'CCM 방식'은 이 계열에만 적용됩니다.":
                        "'CCM 방식'을 선택하면 모든 계열과 기존 개별 설정이 전환되며 개별 변경을 잠급니다."):
                    perCampaign?"이 캠페인에만 적용하며, 전체 기본값은 변경하지 않습니다.":
                    "기존 CCM+격납고 호환과 두 충돌방지 방식의 기본값을 설정합니다.",
                Dock=DockStyle.Fill,ForeColor=GlassTheme.Muted,
                Font=new Font("맑은 고딕",9.5f),BackColor=Color.Transparent,
                TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,2);
            layout.Controls.Add(introduction,0,0);
            var modeGrid=new TableLayoutPanel {Dock=DockStyle.Top,ColumnCount=1,
                RowCount=values.Length+(perCampaign?1:0),
                Height=(perCampaign?56:0)+values.Length*175,
                BackColor=Color.Transparent,Margin=Padding.Empty};
            modeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            int start=0;
            MetalButton inheritedButton=null;
            if(perCampaign)
            {
                modeGrid.RowStyles.Add(new RowStyle(SizeType.Absolute,56));
                var inheritedContainer=new Panel {Dock=DockStyle.Fill,
                    BackColor=Color.Transparent,Margin=new Padding(0,0,0,8)};
                string inheritedText=(inheritedFromFamily?"계열 설정 따르기":"전체 설정 따르기")+
                    " · "+CampaignApplyMode.Name(globalMode);
                inherited=new RadioButton {Text=inheritedText,
                    Checked=selected==null,Visible=false,TabStop=false};
                inheritedContainer.Controls.Add(inherited);
                inheritedButton=new MetalButton {Text=inheritedText,
                    Dock=DockStyle.Fill,Margin=Padding.Empty,AutoSize=false,
                    Font=new Font("맑은 고딕",11,FontStyle.Bold),
                    AccessibleName=inheritedFromFamily?"계열 설정 따르기":"전체 설정 따르기"};
                inheritedContainer.Controls.Add(inheritedButton);
                modeGrid.Controls.Add(inheritedContainer,0,0);
                start=1;
            }
            choices=new RadioButton[values.Length];
            for(int i=0;i<values.Length;i++)
            {
                modeGrid.RowStyles.Add(new RowStyle(SizeType.Absolute,175));
                var radio=new RadioButton {Text=CampaignApplyMode.Name(values[i]),
                    Checked=selected==values[i],Visible=false,TabStop=false};
                choices[i]=radio;
                string marker=values[i]==CampaignApplyMode.CcmFull?"완전 CCM":
                    values[i]==CampaignApplyMode.Ccm?"기존 호환":
                    values[i]==CampaignApplyMode.Conflict?"기본 권장":"Bank 포함";
                var card=new ApplyModeCard(CampaignApplyMode.Name(values[i]),
                    CampaignApplyMode.Explain(values[i]),marker) {Dock=DockStyle.Fill,
                    Margin=new Padding(0,0,0,9)};
                cards[i]=card;
                card.Controls.Add(radio);
                int current=i;
                card.Activated+=delegate {choices[current].Checked=true;};
                modeGrid.Controls.Add(card,0,start+i);
            }
            if(!perCampaign&&!values.Contains(selected))
                choices[Array.IndexOf(values,CampaignApplyMode.Conflict)].Checked=true;
            bool adjusting=false;
            Action refresh=delegate {
                for(int i=0;i<cards.Length;i++)cards[i].Chosen=choices[i].Checked;
                if(inheritedButton!=null){
                    inheritedButton.Primary=inherited!=null&&inherited.Checked;
                    inheritedButton.Invalidate();
                }
            };
            foreach(var choice in choices)
                choice.CheckedChanged+=delegate {
                    if(adjusting||!choice.Checked)return;
                    adjusting=true;
                    foreach(var other in choices)if(other!=choice)other.Checked=false;
                    if(inherited!=null)inherited.Checked=false;
                    adjusting=false;refresh();
                };
            if(inherited!=null)
            {
                inherited.CheckedChanged+=delegate {
                    if(adjusting||!inherited.Checked)return;
                    adjusting=true;foreach(var other in choices)other.Checked=false;
                    adjusting=false;refresh();
                };
                inheritedButton.Click+=delegate{inherited.Checked=true;};
            }
            refresh();
            var scroll=new DarkScrollPanel(modeGrid) {Dock=DockStyle.Fill,
                BackColor=Color.Transparent,HideUnusedScrollBar=true};
            layout.Controls.Add(scroll,0,1);
            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=1,
                ColumnCount=3,
                BackColor=Color.Transparent,Margin=Padding.Empty};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,118));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,159));
            var status=new Label {Text="선택 후 '변경 적용'으로 저장합니다.",
                ForeColor=GlassTheme.Muted,BackColor=Color.Transparent,
                Font=new Font("맑은 고딕",9.0f),TextAlign=ContentAlignment.MiddleLeft,
                Dock=DockStyle.Fill,Margin=Padding.Empty};
            footer.Controls.Add(status,0,0);
            int cancelColumn=1,saveColumn=2;
            var cancel=new MetalButton {Text="취소",DialogResult=DialogResult.Cancel,
                Dock=DockStyle.Fill,AutoSize=false,Margin=new Padding(3,5,8,4)};
            // A modeless child Form embedded inside Hangar needs an explicit
            // close; DialogResult on a button only auto-closes modal windows.
            cancel.Click+=delegate { DialogResult=DialogResult.Cancel;Close(); };
            var save=new MetalButton {Text="변경 적용",Primary=true,
                Dock=DockStyle.Fill,AutoSize=false,Margin=new Padding(5,5,0,4),
                Font=new Font("맑은 고딕",10.5f,FontStyle.Bold)};
            save.Click+=delegate {
                int chosen=Array.FindIndex(choices,button=>button.Checked);
                if(!(inherited!=null&&inherited.Checked)&&chosen<0){
                    MessageBox.Show(this,"적용 방식을 선택해 주세요.","모드 적용 방식");return;
                }
                SelectedMode=inherited!=null&&inherited.Checked?null:values[chosen];
                DialogResult=DialogResult.OK;Close();
            };
            footer.Controls.Add(cancel,cancelColumn,0);footer.Controls.Add(save,saveColumn,0);
            layout.Controls.Add(footer,0,2);
            Controls.Add(layout);
            AcceptButton=save;CancelButton=cancel;
        }
    }

    // The fourth CCM mode is a per-campaign-family action, never a global
    // default. This picker is reached from the fourth card in the normal mode
    // dialog and commits only the one selected WoL/HotS/LotV/Nova slot.
    // The family-customization dialog is intentionally a different, fixed
    // 2x2 screen: all four modes remain visible without dragging or scrolling.
    internal sealed class CampaignFamilyModeCard : Control
    {
        readonly string title,description,marker;
        readonly Font titleFont=new Font("맑은 고딕",10.6f,FontStyle.Bold);
        readonly Font descriptionFont=new Font("맑은 고딕",8.9f);
        readonly Font markerFont=new Font("맑은 고딕",8.3f,FontStyle.Bold);
        bool chosen,hovered;
        public event EventHandler Activated;
        public bool Chosen {get{return chosen;}set{if(chosen==value)return;chosen=value;Invalidate();}}
        public CampaignFamilyModeCard(string name,string detail,string tag)
        {
            title=name;description=detail;marker=tag;Text=name;
            AccessibleName=name;AccessibleDescription=detail;
            AccessibleRole=AccessibleRole.PushButton;TabStop=true;Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|
                ControlStyles.SupportsTransparentBackColor|ControlStyles.Selectable,true);
            BackColor=Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e){hovered=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hovered=false;Invalidate();base.OnMouseLeave(e);}
        protected override bool IsInputKey(Keys keyData){
            return keyData==Keys.Enter||keyData==Keys.Space||base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e){
            if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space){
                e.Handled=true;e.SuppressKeyPress=true;OnClick(EventArgs.Empty);return;
            }
            base.OnKeyDown(e);
        }
        protected override void OnClick(EventArgs e){
            base.OnClick(e);if(Activated!=null)Activated(this,EventArgs.Empty);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r=new Rectangle(1,1,Math.Max(1,Width-3),Math.Max(1,Height-4));
            using(var path=new System.Drawing.Drawing2D.GraphicsPath())
            using(var fill=new System.Drawing.Drawing2D.LinearGradientBrush(r,
                Color.FromArgb(chosen?232:hovered?219:205,GlassTheme.Surface),
                Color.FromArgb(chosen?221:hovered?211:195,GlassTheme.Field),
                System.Drawing.Drawing2D.LinearGradientMode.Vertical))
            {
                const int cut=9;
                path.AddPolygon(new[]{new Point(r.Left,r.Top),new Point(r.Right-cut,r.Top),
                    new Point(r.Right,r.Top+cut),new Point(r.Right,r.Bottom),
                    new Point(r.Left+cut,r.Bottom),new Point(r.Left,r.Bottom-cut)});
                g.FillPath(fill,path);
                using(var line=new Pen(Color.FromArgb(chosen?105:hovered?65:35,
                    chosen?GlassTheme.Accent:GlassTheme.Muted),chosen?1.5f:1f))g.DrawPath(line,path);
            }
            if(chosen)
                using(var pen=new Pen(GlassTheme.Accent,4f))g.DrawLine(pen,4,12,4,Math.Max(12,Height-17));
            else if(Focused)
                using(var pen=new Pen(GlassTheme.Muted,2f))g.DrawLine(pen,4,12,4,Math.Max(12,Height-17));
            TextRenderer.DrawText(g,marker,markerFont,new Rectangle(18,11,Width-36,19),
                chosen?GlassTheme.Accent:GlassTheme.Muted,
                TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g,title,titleFont,new Rectangle(18,34,Width-36,38),
                GlassTheme.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g,description,descriptionFont,
                new Rectangle(18,78,Width-36,Math.Max(20,Height-96)),GlassTheme.Muted,
                TextFormatFlags.Left|TextFormatFlags.Top|TextFormatFlags.WordBreak|
                TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix);
        }
        internal bool AllTextFits()
        {
            if(Width<280||Height<170)return false;
            Size titleSize=TextRenderer.MeasureText(title,titleFont,
                new Size(Math.Max(100,Width-36),int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            Size descriptionSize=TextRenderer.MeasureText(description,descriptionFont,
                new Size(Math.Max(100,Width-36),int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix);
            return titleSize.Height<=46&&descriptionSize.Height<=Height-96;
        }
        internal string FitReport()
        {
            Size titleSize=TextRenderer.MeasureText(title,titleFont,
                new Size(Math.Max(100,Width-36),int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            Size descriptionSize=TextRenderer.MeasureText(description,descriptionFont,
                new Size(Math.Max(100,Width-36),int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix);
            return "title="+titleSize.Height+",description="+descriptionSize.Height+
                ",descriptionAvailable="+(Height-96);
        }
        protected override void Dispose(bool disposing){
            if(disposing){titleFont.Dispose();descriptionFont.Dispose();markerFont.Dispose();}
            base.Dispose(disposing);
        }
    }
    internal sealed class CampaignFamilyApplyModeDialog : ThemeForm
    {
        readonly string[] values={CampaignApplyMode.CcmFull,CampaignApplyMode.Ccm,
            CampaignApplyMode.Conflict,CampaignApplyMode.ConflictBank};
        readonly RadioButton[] choices=new RadioButton[4];
        readonly CampaignFamilyModeCard[] cards=new CampaignFamilyModeCard[4];
        public string SelectedMode {get;private set;}
        public CampaignFamilyApplyModeDialog(string title,string selected)
        {
            Text=title;ClientSize=new Size(760,620);MinimumSize=new Size(700,570);
            StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
            var layout=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,
                Padding=new Padding(22,17,22,15),BackColor=Color.Transparent,Margin=Padding.Empty};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,108));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,58));
            var header=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,
                BackColor=Color.Transparent,Margin=Padding.Empty};
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute,18));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute,31));
            header.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            header.Controls.Add(new Label {Text="CAMPAIGN HANGAR  /  CUSTOM MODE",
                Dock=DockStyle.Fill,Font=new Font("Consolas",8.7f,FontStyle.Bold),
                ForeColor=GlassTheme.Accent,BackColor=Color.Transparent,
                TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,0);
            header.Controls.Add(new Label {Text="캠페인별 커스텀 적용 방식",
                Dock=DockStyle.Fill,Font=new Font("맑은 고딕",13.1f,FontStyle.Bold),
                ForeColor=GlassTheme.Text,BackColor=Color.Transparent,
                TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,1);
            header.Controls.Add(new Label {Text="선택한 계열에만 적용됩니다. 네 가지 방식을 한 화면에서 비교하고 선택하세요.",
                Dock=DockStyle.Fill,Font=new Font("맑은 고딕",9.1f),
                ForeColor=GlassTheme.Muted,BackColor=Color.Transparent,
                TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,2);
            layout.Controls.Add(header,0,0);
            var grid=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,
                BackColor=Color.Transparent,Margin=Padding.Empty,Padding=Padding.Empty};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            for(int i=0;i<values.Length;i++)
            {
                string mode=values[i];
                var radio=new RadioButton {Text=CampaignApplyMode.Name(mode),Checked=selected==mode,
                    Visible=false,TabStop=false};
                choices[i]=radio;
                string marker=mode==CampaignApplyMode.CcmFull?"완전 CCM":
                    mode==CampaignApplyMode.Ccm?"기존 호환":
                    mode==CampaignApplyMode.Conflict?"기본 권장":"Bank 포함";
                string displayName=mode==CampaignApplyMode.ConflictBank?
                    "모드·맵·Bank 충돌방지":CampaignApplyMode.Name(mode);
                var card=new CampaignFamilyModeCard(displayName,
                    CampaignApplyMode.ExplainFamily(mode),marker) {Dock=DockStyle.Fill,
                    Margin=new Padding(5)};
                cards[i]=card;card.Controls.Add(radio);
                int current=i;card.Activated+=delegate{choices[current].Checked=true;};
                grid.Controls.Add(card,i%2,i/2);
            }
            if(!values.Contains(selected))choices[2].Checked=true;
            bool adjusting=false;
            Action refresh=delegate{for(int i=0;i<cards.Length;i++)cards[i].Chosen=choices[i].Checked;};
            foreach(var choice in choices)choice.CheckedChanged+=delegate{
                if(adjusting||!choice.Checked)return;
                adjusting=true;foreach(var other in choices)if(other!=choice)other.Checked=false;
                adjusting=false;refresh();
            };
            refresh();layout.Controls.Add(grid,0,1);
            var footer=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,
                BackColor=Color.Transparent,Margin=Padding.Empty};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,112));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));
            footer.Controls.Add(new Label {Text="선택 완료를 누르면 임시 선택에 반영됩니다. 최종 저장은 설정 화면에서 진행합니다.",
                Dock=DockStyle.Fill,Font=new Font("맑은 고딕",8.8f),ForeColor=GlassTheme.Muted,
                BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty},0,0);
            var cancel=new MetalButton {Text="취소",Dock=DockStyle.Fill,AutoSize=false,
                Margin=new Padding(3,5,8,4)};
            cancel.Click+=delegate{DialogResult=DialogResult.Cancel;Close();};
            var save=new MetalButton {Text="선택 완료",Primary=true,Dock=DockStyle.Fill,
                AutoSize=false,Margin=new Padding(5,5,0,4),
                Font=new Font("맑은 고딕",10.2f,FontStyle.Bold)};
            save.Click+=delegate{
                int chosen=Array.FindIndex(choices,x=>x.Checked);
                if(chosen<0){MessageBox.Show(this,"적용 방식을 선택해 주세요.","캠페인별 커스텀 변경");return;}
                SelectedMode=values[chosen];DialogResult=DialogResult.OK;Close();
            };
            footer.Controls.Add(cancel,1,0);footer.Controls.Add(save,2,0);
            layout.Controls.Add(footer,0,2);Controls.Add(layout);
            AcceptButton=save;CancelButton=cancel;
        }
    }
}

namespace CampaignHangar {
 internal sealed class FamilyAppliedRecord {
  public string current {get;set;} public string previous {get;set;}
 }
 internal static class FamilyActivationHistory {
  internal static readonly string[] Slots={"wol","hots","lotv","nco"};
  internal static bool ValidSlot(string slot){return Slots.Contains(slot);}
  static string FilePath(string root){return Path.Combine(root,"campaign-ccm-family-activation.json");}
  internal static Dictionary<string,FamilyAppliedRecord> Read(string root){
   MoveJournalWriter.JournalProof proof;return ReadBound(root,out proof);
  }
  static Dictionary<string,FamilyAppliedRecord> ReadBound(string root,out MoveJournalWriter.JournalProof proof){
   var rows=Library.ReadBoundJson<Dictionary<string,FamilyAppliedRecord>>(FilePath(root),65536,out proof);
   if(proof==null)return new Dictionary<string,FamilyAppliedRecord>();
   if(rows==null||rows.Any(x=>!ValidSlot(x.Key)||x.Value==null||
    (x.Value.current??"").Length>160||(x.Value.previous??"").Length>160))throw new InvalidDataException("캠페인별 적용 이력을 읽을 수 없습니다.");
   return rows;
  }
  internal static void Record(string root,string slot,string id,string prior){
   if(!ValidSlot(slot)||String.IsNullOrWhiteSpace(id))return;
   MoveJournalWriter.JournalProof proof;var rows=ReadBound(root,out proof);
   Update(rows,slot,id,prior);Library.WriteBoundJson(FilePath(root),rows,proof);
  }
  static void Update(Dictionary<string,FamilyAppliedRecord> rows,string slot,string id,string prior){
   FamilyAppliedRecord row;if(!rows.TryGetValue(slot,out row))row=new FamilyAppliedRecord();
   if(row.current==id)return;
   string previous=!String.IsNullOrWhiteSpace(prior)&&prior!=id?prior:row.current;
   row.previous=previous==id?row.previous:previous;row.current=id;rows[slot]=row;
  }
  internal static void RecordTransition(string root,string slot,string id,Dictionary<string,FamilyAppliedRecord> before){
   if(!ValidSlot(slot)||String.IsNullOrWhiteSpace(id))return;
   MoveJournalWriter.JournalProof proof;var rows=ReadBound(root,out proof);
   foreach(var old in before)if(ValidSlot(old.Key)&&!rows.ContainsKey(old.Key))rows[old.Key]=new FamilyAppliedRecord{current=old.Value.current,previous=old.Value.previous};
   FamilyAppliedRecord prior;before.TryGetValue(slot,out prior);Update(rows,slot,id,prior==null?null:prior.current);
   Library.WriteBoundJson(FilePath(root),rows,proof);
  }
  internal static Dictionary<string,string> Project(Dictionary<string,FamilyAppliedRecord> rows,
   Dictionary<string,string> actual,Dictionary<string,string> legacyPrevious){
   var labels=new Dictionary<string,string>();
   foreach(var id in actual.Values.Where(x=>!String.IsNullOrWhiteSpace(x)))labels[id]="현재 적용";
   foreach(string slot in Slots){
    string active;actual.TryGetValue(slot,out active);FamilyAppliedRecord row;rows.TryGetValue(slot,out row);
    string previous=row==null?null:row.current==active?row.previous:row.current;
    if(String.IsNullOrWhiteSpace(previous))legacyPrevious.TryGetValue(slot,out previous);
    if(!String.IsNullOrWhiteSpace(previous)&&previous!=active&&!labels.ContainsKey(previous))labels[previous]="직전 적용";
   }
   return labels;
  }
 }
 public sealed partial class Library {
  internal Dictionary<string,string> AppliedFamilies(State state=null){
   state=state??Current();var result=new Dictionary<string,string>();
   if(IsVanillaCcmActive)foreach(var branch in VanillaActive().branches)
    if(FamilyActivationHistory.ValidSlot(branch.slot)&&!String.IsNullOrWhiteSpace(branch.campaign))result[branch.slot]=branch.campaign;
   if(!String.IsNullOrWhiteSpace(state.active)){
    Campaign item=null;try{item=FindVersion(state.active,state.versionKey);}catch(Exception){}
    if(item!=null&&FamilyActivationHistory.ValidSlot(item.slot))result[item.slot]=item.id;
   }
   return result;
  }
  internal static bool IsCcmApplicationMode(string mode){return mode==CampaignApplyMode.Ccm||mode==CampaignApplyMode.CcmFull;}
  internal Dictionary<string,string> CcmAppliedFamilies(){
   var result=new Dictionary<string,string>();
   if(IsVanillaCcmActive)foreach(var branch in VanillaActive().branches)
    if(FamilyActivationHistory.ValidSlot(branch.slot)&&!String.IsNullOrWhiteSpace(branch.campaign))result[branch.slot]=branch.campaign;
   var state=Current();if(IsCcmApplicationMode(state.applyMode)&&!String.IsNullOrWhiteSpace(state.active)){
    var item=FindVersion(state.active,state.versionKey);if(item!=null&&FamilyActivationHistory.ValidSlot(item.slot))result[item.slot]=item.id;
   }
   return result;
  }
  internal Dictionary<string,FamilyAppliedRecord> CaptureFamilyHistory(){
   var rows=CcmAppliedFamilies().ToDictionary(x=>x.Key,x=>new FamilyAppliedRecord{current=x.Value});
   return rows;
  }
  internal string AppliedFamilyBefore(string slot){string id;return AppliedFamilies().TryGetValue(slot,out id)?id:null;}
  internal void RememberFamilyApplication(Campaign item,Dictionary<string,FamilyAppliedRecord> before){
   try{if(item!=null&&IsCcmApplicationMode(Current().applyMode))FamilyActivationHistory.RecordTransition(Root,item.slot,item.id,before);}
   catch(Exception e){System.Diagnostics.Trace.WriteLine("캠페인별 적용 이력 원본 보존: "+e.Message);}
  }
  internal Dictionary<string,string> FamilyApplicationLabels(State state=null){
   state=state??Current();
   if(!IsVanillaCcmActive&&!IsCcmApplicationMode(state.applyMode)){
    var global=new Dictionary<string,string>();if(!String.IsNullOrWhiteSpace(state.active))global[state.active]="현재 적용";
    if(!String.IsNullOrWhiteSpace(state.previousActive)&&state.previousActive!=state.active)global[state.previousActive]="직전 적용";
    return global;
   }
   Dictionary<string,FamilyAppliedRecord> rows;
   try{rows=FamilyActivationHistory.Read(Root);}catch(Exception){rows=new Dictionary<string,FamilyAppliedRecord>();}
   var previous=new Dictionary<string,string>();
   return FamilyActivationHistory.Project(rows,AppliedFamilies(state),previous);
  }
 }
}
