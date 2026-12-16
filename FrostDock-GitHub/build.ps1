param([string]$game='E:/SteamLibrary/steamapps/common/Barotrauma',[switch]$CoreOnly)
$ErrorActionPreference='Stop'
$runtime=(Get-ChildItem 'C:/Program Files/dotnet/shared/Microsoft.NETCore.App/8.*' -Directory | Sort-Object {[version]$_.Name} | Select-Object -Last 1).FullName
function Compile-FrostDock($source,$out,$kind,$extra=@()) {
    $refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach($file in @((Get-ChildItem "$runtime/*.dll" -Exclude System.Collections.Immutable.dll).FullName)+@("$game/0Harmony.dll","$game/System.Collections.Immutable.dll")+$extra) {
        try { $null=[Reflection.AssemblyName]::GetAssemblyName($file) } catch { continue }
        $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file))
    }
    $tree=foreach($src in $source) { [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($src)) }
    $opts=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]$kind)
    $c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create([IO.Path]::GetFileNameWithoutExtension($out),[Microsoft.CodeAnalysis.SyntaxTree[]]@($tree),$refs,$opts)
    $mem=[IO.MemoryStream]::new()
    $result=$c.Emit($mem)
    if(!$result.Success) { throw ($result.Diagnostics -join "`n") }
    [IO.File]::WriteAllBytes($out,$mem.ToArray())
}
Compile-FrostDock @("$PSScriptRoot/Startup.cs","$PSScriptRoot/Dock.cs") "$PSScriptRoot/FrostDock.dll" DynamicallyLinkedLibrary
if(!$CoreOnly) {
    $extra=@("$PSScriptRoot/FrostDock.dll")+@('Barotrauma','BarotraumaCore','Facepunch.Steamworks.Win64','MonoGame.Framework.Windows.NetStandard','XNATypes' | ForEach-Object {"$game/$_.dll"})
    Compile-FrostDock "$PSScriptRoot/Ui.cs" "$PSScriptRoot/FrostDock.Client.dll" DynamicallyLinkedLibrary $extra
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$PSScriptRoot\FrostDock.exe" "$PSScriptRoot\Launcher.cs"
    if($LASTEXITCODE) { throw 'Launcher compile failed' }
}
