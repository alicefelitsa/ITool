param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$Version)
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
    $dest=[IO.Path]::ChangeExtension($path,'json')
    $manifest|ConvertTo-Json -Depth 4 -Compress|Set-Content -LiteralPath $dest -Encoding utf8NoBOM
    Get-Item -LiteralPath $dest|Select-Object FullName,Length
}finally{
    $reader.Dispose()
    $zip.Dispose()
}
