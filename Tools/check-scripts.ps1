# Compiles every script in Assets\Scripts and Assets\Editor with Unity's own C# compiler.
# It catches syntax and type errors without opening the Unity editor.
# Run from anywhere:  powershell -ExecutionPolicy Bypass -File Tools\check-scripts.ps1
# It writes nothing into the project. The output DLL goes to the temp folder.

param(
    [string]$UnityRoot = "C:\Program Files\Unity\Hub\Editor\6000.0.58f2\Editor"
)

$project = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $UnityRoot "Data\DotNetSdkRoslyn\csc.dll"
$dotnet = Join-Path $UnityRoot "Data\NetCoreRuntime\dotnet.exe"
$engineDir = Join-Path $UnityRoot "Data\Managed\UnityEngine"
$netstandard = Join-Path $UnityRoot "Data\NetStandard\ref\2.1.0\netstandard.dll"
$unityEditorDll = Join-Path $UnityRoot "Data\Managed\UnityEditor.dll"

if (-not (Test-Path $csc) -or -not (Test-Path $dotnet)) {
    Write-Output "Unity compiler not found under $UnityRoot. Pass -UnityRoot with the right folder."
    exit 2
}

# References: the engine modules, netstandard, and the packages the editor already compiled.
$refs = @($netstandard, $unityEditorDll)
$refs += Get-ChildItem (Join-Path $engineDir "UnityEngine*.dll") | ForEach-Object { $_.FullName }
$refs += Get-ChildItem (Join-Path $project "Library\ScriptAssemblies\*.dll") |
    Where-Object { $_.Name -notlike "Assembly-CSharp*" } | ForEach-Object { $_.FullName }

$sources = @(
    Get-ChildItem (Join-Path $project "Assets\Scripts") -Filter *.cs -Recurse
    Get-ChildItem (Join-Path $project "Assets\Editor") -Filter *.cs -Recurse
) | ForEach-Object { $_.FullName }
$outFile = Join-Path $env:TEMP "delivery-scripts-check.dll"

$cscArgs = @(
    $csc, "-nologo", "-target:library", "-langversion:latest", "-nullable:disable",
    "-nowarn:CS0168,CS0219,CS0414,CS0649,CS0169,CS0108,CS0114,CS8632",
    "-out:$outFile"
)
$cscArgs += $refs | ForEach-Object { "-r:$_" }
$cscArgs += $sources

$lines = & $dotnet @cscArgs
$errors = $lines | Where-Object { $_ -match "error CS" }
$errors | ForEach-Object { Write-Output $_ }

if ($LASTEXITCODE -eq 0 -and -not $errors) {
    Write-Output ("OK: " + $sources.Count + " scripts compiled with no errors.")
    exit 0
}
Write-Output ("FAILED: " + @($errors).Count + " error(s).")
exit 1
