param(
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$Scratch,
    [hashtable]$Headers=@{}
)
$ErrorActionPreference='Stop'
$repo='alicefelitsa/ITool'
$bases=@()
for($page=1;$bases.Count -lt 10;$page++){
    $releases=Invoke-RestMethod "https://api.github.com/repos/$repo/releases?per_page=100&page=$page" -Headers $Headers
    $bases+=@($releases | Where-Object {
        !$_.draft -and !$_.prerelease -and $_.tag_name -cmatch '^v\d+\.\d+\.\d+$' -and
        [version]$_.tag_name.Substring(1) -lt $Version
    })
    if($releases.Count -lt 100){break}
}
$bases=$bases | Sort-Object {[version]$_.tag_name.Substring(1)} -Descending | Select-Object -First 10
foreach($release in $bases){
    $tag=$release.tag_name
    $name="ITool-$($tag.Substring(1))-win-x64.zip"
    $asset=$release.assets | Where-Object {$_.name -ceq $name -and $_.state -eq 'uploaded'}
    if($asset.digest -notmatch '^sha256:[0-9a-f]{64}$' -or !$asset.digest){throw "Missing verified package for $tag"}
    $path=Join-Path "$PSScriptRoot/../dist" $name
    if(!(Test-Path -LiteralPath $path) -or "sha256:$((Get-FileHash -LiteralPath $path).Hash)" -ne $asset.digest){
        $path=Join-Path $Scratch $name
        Write-Host "Downloading patch base $tag"
        Invoke-WebRequest "https://github.com/$repo/releases/download/$tag/$name" -OutFile $path -MaximumRetryCount 2 -TimeoutSec 240
        if("sha256:$((Get-FileHash -LiteralPath $path).Hash)" -ne $asset.digest){throw "Package checksum mismatch for $tag"}
    }
    (Resolve-Path -LiteralPath $path).Path
}
