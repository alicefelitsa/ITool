# Only remove generated releases. Keep only the current release.
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath "$PSScriptRoot/dist")
if($root.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected dist link'}
$releases=Get-ChildItem -LiteralPath $root.FullName -File |
    Where-Object Name -Match '^(ITool|ImageTool)-\d+\.\d+(\.\d+)?-win-x64\.zip$' |
    Sort-Object {[version]($_.Name.Split('-')[1])} -Descending
$latest=($releases | Select-Object -First 1).Name -replace '-win-x64\.zip$',''
$optional='birefnet-lite.onnx','isnet-general-use.onnx','lama_512_fp16.onnx','lama_fp32.onnx'
foreach($zipFile in ($releases|Select-Object -Skip 1)){
    $product,$tag=$zipFile.Name.Split('-')[0,1]
    $name=if($tag -eq '1.1'){'ImageTool'}else{"$product-$tag"}
    $folder=Join-Path $root.FullName $name
    if(Test-Path -LiteralPath $folder){
        $target=Get-Item -LiteralPath $folder
        if(!$target.PSIsContainer -or $target.Parent.FullName -ne $root.FullName -or
            ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unsafe path $folder"}
        $items=Get-ChildItem -LiteralPath $folder -Recurse -Force
        if($items|Where-Object {$_.Attributes -band [IO.FileAttributes]::ReparsePoint}){continue}
        $archive=[IO.Compression.ZipFile]::OpenRead($zipFile.FullName)
        $verified=$true
        try{
            foreach($file in ($items|Where-Object {!$_.PSIsContainer})){
                $relative=[IO.Path]::GetRelativePath($folder,$file.FullName).Replace('\','/')
                if($tag -eq '1.1'){$relative="ImageTool/$relative"}
                $entry=$archive.GetEntry($relative)
                if(!$entry -and $relative -eq 'ITool/Models/u2net.onnx' -and $file.Length -eq 175997641 -and
                    (Get-FileHash -LiteralPath $file.FullName).Hash -eq '8D10D2F3BB75AE3B6D527C77944FC5E7DCD94B29809D47A739A7A728A912B491'){continue}
                # Carry local downloads into the extracted build, never into the release ZIP.
                if(!$entry -and $file.Name -in $optional -and $relative -eq "ITool/Models/$($file.Name)"){
                    $out=$root.FullName
                    foreach($part in $latest,'ITool','Models'){
                        $out=Join-Path $out $part
                        $dir=Get-Item -LiteralPath $out
                        if(!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unsafe path $out"}
                    }
                    $dest=Join-Path $out $file.Name
                    if(!(Test-Path -LiteralPath $dest)){[IO.File]::Copy($file.FullName,$dest)}
                    if(((Get-Item -LiteralPath $dest).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unexpected link $dest"}
                    if((Get-FileHash -LiteralPath $dest).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash){continue}
                }
                if(!$entry -or $entry.Length -ne $file.Length){$verified=$false;break}
                $stream=$entry.Open()
                try{$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
                if($hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){$verified=$false;break}
            }
        }finally{$archive.Dispose()}
        if(!$verified){Write-Warning "Keeping modified release $folder";continue}
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
    Remove-Item -LiteralPath $zipFile.FullName -Force
}


