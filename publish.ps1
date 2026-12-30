param([string[]]$PreviousArchive)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk/dotnet.exe){Resolve-Path .sdk/dotnet.exe}else{'dotnet'}

$version=([xml](Get-Content src/ITool.csproj -Raw)).Project.PropertyGroup.Version
$dir="$PSScriptRoot/src/obj/portable-fast/ITool"
$dist=New-Item -ItemType Directory -Force -Path "$PSScriptRoot/dist"
& $dotnet publish src/ITool.csproj -r win-x64 -c Release --self-contained true -p:DebugType=None -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o $dir
if($LASTEXITCODE){throw 'Publish failed'}
$crt=Get-ChildItem -Path "${env:ProgramFiles(x86)}/Microsoft Visual Studio/*/*/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT","$env:ProgramFiles/Microsoft Visual Studio/*/*/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT" -Directory -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
if(!$crt){throw 'VC redistributable directory missing'}
foreach($file in 'msvcp140.dll','msvcp140_1.dll','vcruntime140.dll','vcruntime140_1.dll'){Copy-Item (Join-Path $crt.FullName $file) $dir}
Copy-Item README.md "$dir/使用说明.txt"
$notices=New-Item -ItemType Directory "$dir/Notices" -Force
$packages=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$HOME/.nuget/packages"}
Copy-Item "$packages/magick.net-q8-x64/15.1.2/Notice.txt" "$notices/Magick.txt"
Copy-Item "$packages/microsoft.ml.onnxruntime/1.22.1/LICENSE" "$notices/ONNX.txt"
Copy-Item "$packages/microsoft.ml.onnxruntime/1.22.1/ThirdPartyNotices.txt" "$notices/ONNX-ThirdParty.txt"
$runtime=(& $dotnet --list-runtimes | Where-Object {$_ -match '^Microsoft.NETCore.App 10\.'} | Select-Object -Last 1).Split(' ')[1]
Copy-Item "$packages/microsoft.windowsdesktop.app.runtime.win-x64/$runtime/LICENSE" "$notices/Desktop.txt"
Copy-Item "$packages/microsoft.netcore.app.runtime.win-x64/$runtime/LICENSE.TXT" "$notices/DotNet.txt"
Copy-Item "$packages/microsoft.netcore.app.runtime.win-x64/$runtime/THIRD-PARTY-NOTICES.TXT" "$notices/DotNet-ThirdParty.txt"
$weights=@(Get-ChildItem $dir -Recurse -Filter *.onnx)
if($weights.Count -ne 2 -or (Get-FileHash "$dir/Models/u2netp.onnx").Hash -ne '309C8469258DDA742793DCE0EBEA8E6DD393174F89934733ECC8B14C76F4DDD8'){throw 'Check bundled fast model'}
if((Get-FileHash "$dir/Models/lama_512_int8.onnx").Hash -ne 'CAB19978ADC306622FE37EF60D4A52103B99C98141D499C2A2366A7ED1255DBE'){throw 'Check bundled LaMa INT8 model'}
$archive="$dist/ITool-$version-win-x64.zip"
Compress-Archive -Path $dir -DestinationPath $archive -Force
$scratch=[IO.Directory]::CreateTempSubdirectory('ITool-bases-')
try{
    if(!$PreviousArchive){
        $PreviousArchive=@(& "$PSScriptRoot/tools/Get-PatchBases.ps1" -Version $version -Scratch $scratch.FullName)
    }
    & "$PSScriptRoot/make-update-index.ps1" -Archive $archive -Version $version -PreviousArchive $PreviousArchive
}finally{
    if($scratch.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
       $scratch.Name.StartsWith('ITool-bases-') -and !($scratch.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        $scratch.Delete($true)
    }
}
Expand-Archive -LiteralPath $archive -DestinationPath "$dist/ITool-$version" -Force
Get-Item $archive | Select-Object FullName,Length
& "$PSScriptRoot/retain-releases.ps1"
