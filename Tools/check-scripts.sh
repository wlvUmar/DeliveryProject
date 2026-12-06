#!/usr/bin/env bash
# Linux version of check-scripts.ps1.
# Compiles every script in Assets/Scripts and Assets/Editor with Unity's own C# compiler.
# It catches syntax and type errors without the Unity editor. Nothing is written into the project.
# Run from anywhere:  bash Tools/check-scripts.sh   (optional: UNITY_ROOT=/path/to/Editor)

UNITY_ROOT="${UNITY_ROOT:-$HOME/Unity/Hub/Editor/6000.0.58f2/Editor}"
PROJECT="$(cd "$(dirname "$0")/.." && pwd)"
CSC="$UNITY_ROOT/Data/DotNetSdkRoslyn/csc.dll"
DOTNET="$UNITY_ROOT/Data/NetCoreRuntime/dotnet"
ENGINE_DIR="$UNITY_ROOT/Data/Managed/UnityEngine"
NETSTANDARD="$UNITY_ROOT/Data/NetStandard/ref/2.1.0/netstandard.dll"
EDITOR_DLL="$UNITY_ROOT/Data/Managed/UnityEditor.dll"

if [ ! -f "$CSC" ] || [ ! -x "$DOTNET" ]; then
    echo "Unity compiler not found under $UNITY_ROOT. Set UNITY_ROOT to the Editor folder."
    exit 2
fi

# References: the engine modules, netstandard, and the packages the editor already compiled.
args=(-nologo -target:library -langversion:latest -nullable:disable
      "-nowarn:CS0168,CS0219,CS0414,CS0649,CS0169,CS0108,CS0114,CS8632"
      "-out:${TMPDIR:-/tmp}/delivery-scripts-check.dll"
      "-r:$NETSTANDARD" "-r:$EDITOR_DLL")
for f in "$ENGINE_DIR"/UnityEngine*.dll; do args+=("-r:$f"); done
for f in "$PROJECT"/Library/ScriptAssemblies/*.dll; do
    case "$(basename "$f")" in Assembly-CSharp*) ;; *) args+=("-r:$f") ;; esac
done

mapfile -t sources < <(find "$PROJECT/Assets/Scripts" "$PROJECT/Assets/Editor" -name '*.cs')
out="$("$DOTNET" "$CSC" "${args[@]}" "${sources[@]}" 2>&1)"
code=$?
errors="$(printf '%s\n' "$out" | grep 'error CS')"
[ -n "$errors" ] && printf '%s\n' "$errors"

if [ $code -eq 0 ] && [ -z "$errors" ]; then
    echo "OK: ${#sources[@]} scripts compiled with no errors."
    exit 0
fi
echo "FAILED: $(printf '%s\n' "$errors" | grep -c 'error CS') error(s)."
exit 1
