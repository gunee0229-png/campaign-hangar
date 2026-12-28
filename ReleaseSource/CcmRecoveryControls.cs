using System.Collections.Generic;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed partial class Hangar
    {
        static IEnumerable<Control> CcmRecoveryControls(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var nested in CcmRecoveryControls(child)) yield return nested;
            }
        }
    }
}