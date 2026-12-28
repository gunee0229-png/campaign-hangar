[CmdletBinding(DefaultParameterSetName='Folder')]
param(
    [Parameter(Mandatory=$true,ParameterSetName='Folder')][string]$Directory,
    [Parameter(Mandatory=$true,ParameterSetName='Archive')][System.IO.Stream]$Archive
)
$ErrorActionPreference='Stop'
# Microsoft.Web.WebView2 1.0.4314.35: lib/net462 and runtimes/win-x64/native.
# Update only with a reviewed SDK change.
$expected=@{
    'Microsoft.Web.WebView2.Core.dll'='ACDD517B951829F763D1255F32DF1E6A936CB8623A7EBFF6B8B24172DEDE6BD6'
    'Microsoft.Web.WebView2.WinForms.dll'='C66437F80886AECF074804B61AF4CC10AD90A95310C8E0A717F31EA377C26B03'
    'WebView2Loader.dll'='D3FCE90BDEECB08596E377DEA6A316354DD8949E32FF09B89D51BE00C14E21B6'
}
$zip=$null
$hash=[Security.Cryptography.SHA256]::Create()
try {
    if ($PSCmdlet.ParameterSetName -eq 'Archive') {
        Add-Type -AssemblyName System.IO.Compression
        $Archive.Position=0
        $zip=[IO.Compression.ZipArchive]::new($Archive,[IO.Compression.ZipArchiveMode]::Read,$true)
    }
    foreach($name in $expected.Keys) {
        if ($null -ne $zip) {
            $items=@($zip.Entries | Where-Object { $_.FullName -eq $name })
            if($items.Count -ne 1 -or $items[0].FullName -cne $name){throw "Missing or ambiguous dependency: $name"}
            $inputStream=$items[0].Open()
        } else {
            $inputStream=[IO.File]::OpenRead([IO.Path]::Combine($Directory,$name))
        }
        try { $actual=[BitConverter]::ToString($hash.ComputeHash($inputStream)).Replace('-','') }
        finally { $inputStream.Dispose() }
        if($actual -cne $expected[$name]){throw "Unexpected WebView2 dependency: $name"}
    }
} finally {
    if($null -ne $zip){$zip.Dispose()}
    $hash.Dispose()
}
