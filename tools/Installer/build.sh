# Builds dist/SMP-Setup.exe. Run from Git Bash: bash tools/Installer/build.sh
# Needs the .NET runtime packs from nuget.org (fetched by "dotnet publish" the first time, about 85 MB).
set -e
cd "$(dirname "$0")"; rm -rf obj; mkdir -p obj ../../dist
dotnet publish ../../src/SkinPlayer/SkinPlayer.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "$(cygpath -w "$PWD/obj/app")" </dev/null | grep -E "error|->" || true
test -f obj/app/SkinPlayer.exe
rm -rf obj/app/Skins obj/app/Visualisers; rm -f obj/app/*.pdb obj/app/*.xml
cp ../../src/SkinPlayer/ThirdParty/LICENCES.txt ../../THIRD-PARTY-NOTICES.txt ../../LICENSE.txt ../../PRIVACY.md ../../TERMS.md obj/app/
P="$(cygpath -u "$USERPROFILE")/.nuget/packages/microsoft.netcore.app.runtime.win-x64"; R="$P/$(ls "$P" | sort -V | tail -1)"
cp "$R/LICENSE.TXT" obj/app/dotnet-licence.txt; cp "$R/THIRD-PARTY-NOTICES.TXT" obj/app/dotnet-notices.txt
for f in obj/app/spotify-client-id.txt obj/app/settings.json; do test ! -e $f || { echo "personal file in the program: $f"; exit 1; }; done
test -z "$(find obj/app -iname "mpvis*" -o -iname "*.wmz")" || { echo "files of others in the program"; exit 1; }
CSC=/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe
ICON=; test -f ../../branding/smp.ico && ICON='/win32icon:..\..\branding\smp.ico'
OPT="$ICON /nologo /optimize /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll"
MSYS_NO_PATHCONV=1 $CSC $OPT '/out:obj\app\Uninstall.exe' Setup.cs
powershell -NoProfile -Command "Add-Type -A System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path 'obj\app').Path, (Join-Path (Get-Location).Path 'obj\payload.zip'), 'Optimal', \$false)"
MSYS_NO_PATHCONV=1 $CSC $OPT '/out:..\..\dist\SMP-Setup.exe' '/resource:obj\payload.zip,payload.zip' Setup.cs
ls -la ../../dist
