#requires -Version 7.0
param([Parameter(Mandatory)][string]$GameManaged,
      [string]$DepsDir = "$PSScriptRoot/deps",
      [string]$Cecil, [string]$CompileRefs)
$ErrorActionPreference='Stop'
$GameManaged=(Resolve-Path -LiteralPath $GameManaged).Path
$DepsDir=(Resolve-Path -LiteralPath $DepsDir).Path
if (!$CompileRefs) {
    if (!$Cecil) { throw 'Specify -Cecil (Mono.Cecil.dll 0.11.5) or -CompileRefs.' }
    Add-Type -Path (Resolve-Path -LiteralPath $Cecil).Path
    $CompileRefs=Join-Path $PSScriptRoot 'ProjectMER/obj/compile-refs'
    [void][IO.Directory]::CreateDirectory($CompileRefs)
    function Expose-Reference($type) {
        if ($type.Name -eq '<Module>') { return }
        if ($type.IsNested) { $type.IsNestedPublic=$true } else { $type.IsPublic=$true }
        foreach ($field in $type.Fields) { if (!$type.HasEvents -or $type.Events.Name -notcontains $field.Name) { $field.IsPublic=$true } }
        foreach ($method in $type.Methods) { $method.IsPublic=$true }
        foreach ($child in $type.NestedTypes) { Expose-Reference $child }
    }
    $reader=[Mono.Cecil.ReaderParameters]::new()
    $reader.AssemblyResolver=[Mono.Cecil.DefaultAssemblyResolver]::new()
    $reader.AssemblyResolver.AddSearchDirectory($GameManaged)
    foreach ($file in 'Mirror.dll','Northwood.SCPSL.dll') {
        $assembly=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameManaged $file),$reader)
        try {
            foreach ($type in $assembly.MainModule.Types) { Expose-Reference $type }
            $assembly.Write((Join-Path $CompileRefs $file))
        } finally { $assembly.Dispose() }
    }
}
$CompileRefs=(Resolve-Path -LiteralPath $CompileRefs).Path
dotnet build "$PSScriptRoot/ProjectMER/ProjectMER.csproj" -c Release "-p:GameManaged=$GameManaged" "-p:DepsDir=$DepsDir" "-p:CompileRefs=$CompileRefs" -v:q
if ($LASTEXITCODE) { throw 'Build failed' }
