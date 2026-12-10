#!/usr/bin/env bash
# Перевірка, що iOS-код FileSearchAI компілюється, без Mac і без iOS-workload.
# Береться публічна довідкова збірка iOS API (Microsoft.iOS.Ref) і Avalonia.iOS з nuget.org,
# і проєкт FileSearchAI.iOS компілюється проти них. Це перевіряє всі типи й виклики iOS API
# у нашому коді; нативне лінкування й запуск — у GitHub Actions (.github/workflows/ios.yml).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

fetch() { # id версія -> розпакований пакет у $WORK/<id>
  curl -fsSL -o "$WORK/$1.nupkg" "https://api.nuget.org/v3-flatcontainer/$1/$2/$1.$2.nupkg"
  python3 -c "import zipfile,sys; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])" "$WORK/$1.nupkg" "$WORK/$1"
}
echo "Завантаження довідкових збірок iOS..."
fetch microsoft.ios.ref.net10.0_26.0 26.0.11017
fetch avalonia.ios 12.2.1

cat > "$WORK/check.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally><NuGetAudit>false</NuGetAudit>
    <NoWarn>CA1416</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$ROOT/FileSearchAI.iOS/*.cs" />
    <Reference Include="$WORK/microsoft.ios.ref.net10.0_26.0/ref/net10.0/Microsoft.iOS.dll" />
    <Reference Include="$WORK/avalonia.ios/lib/net10.0-ios26.0/Avalonia.iOS.dll" />
    <ProjectReference Include="$ROOT/FileSearchAI/FileSearchAI.csproj" />
  </ItemGroup>
</Project>
XML

echo "Компіляція FileSearchAI.iOS проти iOS API..."
dotnet build "$WORK/check.csproj" -nologo -v q
echo "OK: iOS-код компілюється"
