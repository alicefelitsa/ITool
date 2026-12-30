param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$Version,[string[]]$PreviousArchive)
$ErrorActionPreference='Stop'
$path=(Resolve-Path -LiteralPath $Archive).Path
$zip=[IO.Compression.ZipFile]::OpenRead($path)
$reader=[IO.BinaryReader]::new([IO.File]::OpenRead($path))
try {
    # Our small, seekable ZIP uses ordered local headers, no encryption or data descriptors.
    $files=foreach($entry in $zip.Entries){
        if($reader.ReadUInt32() -ne 0x04034b50){throw 'Unexpected ZIP header'}
        $null=$reader.ReadUInt16()
        $flags=$reader.ReadUInt16()
        $method=$reader.ReadUInt16()
        $null=$reader.ReadBytes(8)
        $packed=$reader.ReadUInt32()
        $size=$reader.ReadUInt32()
        $nameSize=$reader.ReadUInt16()
        $extra=$reader.ReadUInt16()
        $name=[Text.Encoding]::UTF8.GetString($reader.ReadBytes($nameSize)).Replace('\','/')
        $null=$reader.ReadBytes($extra)
        $offset=$reader.BaseStream.Position
        if(($flags -band 9) -or $method -notin 0,8 -or $packed -ne $entry.CompressedLength -or
            $size -ne $entry.Length -or !$name.StartsWith('ITool/') -or $name -cne $entry.FullName.Replace('\','/')){
            throw "Unsupported ZIP layout: $name"
        }
        $reader.BaseStream.Position=$offset+$packed
        if(!$entry.Name){continue}
        $stream=$entry.Open()
        try {$sha=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}
        finally {$stream.Dispose()}
        [ordered]@{Name=$name.Substring(6);Offset=$offset;Packed=$packed;Size=$size;Method=$method;Sha256=$sha}
    }
    $manifest=[ordered]@{Schema=1;Version=$Version;ZipSize=$reader.BaseStream.Length;ZipHash=(Get-FileHash -LiteralPath $path).Hash;Files=@($files)}
    if($PreviousArchive){
        if(!('ITool.PatchBuilder' -as [type])){
            Add-Type -Path "$PSScriptRoot/src/BinaryDelta.cs","$PSScriptRoot/tools/PatchBuilder.cs"
        }
        function Read-IToolExecutable([IO.Compression.ZipArchive]$Package){
            $entry=$Package.GetEntry('ITool/ITool.exe')
            if(!$entry -or $entry.Length -gt 200MB){throw 'Invalid base executable'}
            $bytes=[byte[]]::new($entry.Length)
            $stream=$entry.Open()
            try{$stream.ReadExactly($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
            return ,$bytes
        }
        $target=Read-IToolExecutable $zip
        $bases=foreach($base in $PreviousArchive){
            if([IO.Path]::GetFileName($base) -match '^ITool-(\d+\.\d+\.\d+)-win-x64\.zip$'){
                $from=[version]$Matches[1]
                if($from -lt [version]$Version){[pscustomobject]@{From=$from;Path=$base}}
            }elseif($PreviousArchive.Count -eq 1){
                [pscustomobject]@{From=$null;Path=$base}
            }else{throw "Invalid package name: $base"}
        }
        $bases=@($bases|Sort-Object From -Descending -Unique|Select-Object -First 10)
        # 1.11.0 only understands the single Patch field and unqualified filename.
        $legacy=if($bases.From -contains [version]'1.11.0'){'1.11.0'}else{[string]$bases[0].From}
        $manifest.Patches=@()
        foreach($base in $bases){
            $previous=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $base.Path).Path)
            try{$old=Read-IToolExecutable $previous}finally{$previous.Dispose()}
            $patch=[ITool.PatchBuilder]::Create($old,$target)
            if($patch.Length -ge ($files|Where-Object Name -eq 'ITool.exe').Packed -or $patch.Length -gt 32MB){continue}
            $info=[ordered]@{
                From=[string]$base.From
                BaseHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($old))
                Size=$patch.Length
                Sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($patch))
            }
            if($info.From -eq $legacy){
                $manifest.Patch=$info
                $patchPath=[IO.Path]::ChangeExtension($path,'patch')
            }else{
                $manifest.Patches+=$info
                $patchPath=[IO.Path]::ChangeExtension($path,"from-$($info.From).patch")
            }
            [IO.File]::WriteAllBytes($patchPath,$patch)
            Get-Item -LiteralPath $patchPath|Select-Object FullName,Length
        }
    }
    $dest=[IO.Path]::ChangeExtension($path,'json')
    $manifest|ConvertTo-Json -Depth 4 -Compress|Set-Content -LiteralPath $dest -Encoding utf8NoBOM
    Get-Item -LiteralPath $dest|Select-Object FullName,Length
}finally{
    $reader.Dispose()
    $zip.Dispose()
}
