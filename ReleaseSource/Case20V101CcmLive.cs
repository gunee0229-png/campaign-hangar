using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CampaignHangar
{
    public sealed partial class Hangar
    {
        async Task<bool> ApplyInstalledVersion(Campaign item,string versionKey
            )
        {
            return await ApplyInstalledVersionCore(item,versionKey);
        }
    }
}

