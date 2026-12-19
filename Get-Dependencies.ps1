#requires -Version 7.0
param([string]$Destination="$PSScriptRoot/deps")
$ErrorActionPreference='Stop'
[void][IO.Directory]::CreateDirectory($Destination)
foreach ($dep in (Get-Content -LiteralPath "$PSScriptRoot/dependencies.json" -Raw | ConvertFrom-Json)) {
    $pkg=$dep.package.ToLowerInvariant()
    $v=$dep.version
    $file=Join-Path $Destination ([IO.Path]::GetFileName($dep.asset))
    if (Test-Path -LiteralPath $file) {
        if ((Get-FileHash -LiteralPath $file).Hash -ne $dep.sha256) { throw "Different version exists: $file" }
        continue
    }
    $tmp=[IO.Path]::GetTempFileName()
    $stage=[IO.Path]::GetTempFileName()
    try {
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$pkg/$v/$pkg.$v.nupkg" -OutFile $tmp -TimeoutSec 90
        $zip=[IO.Compression.ZipFile]::OpenRead($tmp)
        try {
            $entry=$zip.GetEntry($dep.asset)
            if (!$entry) { throw "Missing $($dep.asset)" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$stage,$true)
        } finally { $zip.Dispose() }
        if ((Get-FileHash -LiteralPath $stage).Hash -ne $dep.sha256) { throw "SHA256 mismatch: $pkg $v" }
        [IO.File]::Copy($stage,$file,$false)
        Write-Output "Verified $pkg $v"
    } finally {
        [IO.File]::Delete($tmp)
        [IO.File]::Delete($stage)
    }
}
