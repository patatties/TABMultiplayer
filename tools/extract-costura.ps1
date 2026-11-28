param([string]$Exe, [string]$OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null
$asm = [Reflection.Assembly]::ReflectionOnlyLoadFrom($Exe)
foreach ($name in $asm.GetManifestResourceNames()) {
    if ($name -notmatch '^costura\.(.+)\.compressed$') { continue }
    $fileName = $Matches[1]
    $src = $asm.GetManifestResourceStream($name)
    $deflate = New-Object IO.Compression.DeflateStream($src, [IO.Compression.CompressionMode]::Decompress)
    $dst = [IO.File]::Create((Join-Path $OutDir $fileName))
    $deflate.CopyTo($dst)
    $dst.Close(); $deflate.Close()
}
Get-ChildItem $OutDir -Filter *.dll | ForEach-Object {
    try { $n = [Reflection.AssemblyName]::GetAssemblyName($_.FullName); "{0,-32} {1}" -f $_.Name, $n.Version } catch { "{0,-32} (not an assembly)" -f $_.Name }
}
