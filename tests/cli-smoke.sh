#!/usr/bin/env bash
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
workspace="$(mktemp -d)"
trap 'rm -rf -- "$workspace"' EXIT
export NUGET_PACKAGES="$workspace/nuget"
packages="${NIXSHARP_PACKAGE_OUTPUT:-$workspace/packages}"
cli="$workspace/tools/nixsharp"

dotnet restore "$repo/src/NixSharp.Cli" --locked-mode -m:1
dotnet pack "$repo/src/NixSharp" --configuration Release --no-restore --output "$packages" -m:1
dotnet pack "$repo/src/NixSharp.Cli" --configuration Release --no-restore --output "$packages" -m:1
dotnet tool install NixSharp.Cli --tool-path "$workspace/tools" --source "$packages"
export RestoreSources="$packages"

"$cli" init "$workspace/system"
"$cli" init "$workspace/module" --module
"$cli" init "$workspace/home" --home

cd "$workspace"
"$cli" generate --project system --output system/flake.nix
cp system/flake.nix first.nix
"$cli" generate --project system --output system/flake.nix --verify
printf '\n# stale\n' >> system/flake.nix
cp system/flake.nix stale.nix
if "$cli" generate --project system --output system/flake.nix --verify; then
  echo 'Expected verification to reject stale output' >&2
  exit 1
fi
cmp stale.nix system/flake.nix
"$cli" generate --project system --output system/flake.nix
cmp first.nix system/flake.nix
"$cli" generate --project module --output module/nixsharp.nix
"$cli" generate --project home --output home/flake.nix
grep -q homeConfigurations home/flake.nix

printf '{}\n' > native.nix
if "$cli" generate --project module --output native.nix; then
  echo 'Expected generation to reject a native file' >&2
  exit 1
fi
printf '{}\n' | cmp - native.nix

cp module/Program.cs original.cs
cat > module/Program.cs <<'CS'
using NixSharp;
var configuration = new NixModule().Set(NixOs.Services.OpenSsh.Enable, "not a boolean");
NixOutput.Write(args, configuration.Expression());
CS
cp module/nixsharp.nix original.nix
if "$cli" generate --project module --output module/nixsharp.nix > compiler.log 2>&1; then
  echo 'Expected the compiler to reject an incompatible option value' >&2
  exit 1
fi
grep -q 'error CS' compiler.log
cmp original.nix module/nixsharp.nix
mv original.cs module/Program.cs

# These shims verify CLI argument forwarding without executing an activation command.
mkdir "$workspace/native-tools"
for name in nixos-rebuild home-manager; do
  cat > "$workspace/native-tools/$name" <<'SH'
#!/bin/sh
printf '%s\n' "$@"
SH
  chmod +x "$workspace/native-tools/$name"
done
test "$(PATH="$workspace/native-tools:$PATH" "$cli" rebuild starter --flake system | head -n 1)" = build
test "$(PATH="$workspace/native-tools:$PATH" "$cli" rebuild alex --home --flake home | head -n 1)" = build

if [[ "${1:-}" != --nix ]]; then
  exit 0
fi

nixpkgs="${NIXSHARP_TEST_NIXPKGS:-github:NixOS/nixpkgs/d57af924f160a5084293c71c2043f058bd1cdb60}"
home_manager="${NIXSHARP_TEST_HOME_MANAGER:-github:nix-community/home-manager/fd0956c99c41ae3c13a73a638f1f7e963aebc4ab}"
fixture="$workspace/flake with spaces"
mkdir "$fixture"
cat > "$fixture/flake.nix" <<NIX
{
  inputs.nixpkgs.url = "$nixpkgs";
  inputs.home-manager.url = "$home_manager";
  inputs.home-manager.inputs.nixpkgs.follows = "nixpkgs";
  outputs = { nixpkgs, ... }:
    let smoke = nixpkgs.legacyPackages.x86_64-linux.writeText "nixsharp-smoke" "built";
    in {
      nixosConfigurations.smoke.config.system.build.toplevel = smoke;
      homeConfigurations."alex@smoke".activationPackage = smoke;
    };
}
NIX

"$cli" check --flake "$fixture"
"$cli" build smoke --flake "$fixture"
test "$(cat result)" = built
"$cli" build 'alex@smoke' --home --flake "$fixture"
test "$(cat result)" = built
"$cli" sdk x86_64-linux --flake "$fixture" --output module/Nixpkgs.g.cs
"$cli" sdk x86_64-linux --flake "$fixture" --home --output module/HomeManager.g.cs
"$cli" sdk x86_64-linux --flake "$fixture" --home --output module/HomeManager.g.cs --verify
grep -q 'Option<bool> Enable' module/HomeManager.g.cs
cat > module/Program.cs <<'CS'
using NixSharp;
using NixSharp.Generated;
var home = HomeConfiguration.Define(home =>
{
    home.Home.Username = "alex";
    home.Home.HomeDirectory = "/home/alex";
    home.Programs.Git.Enable = true;
    home.Programs.Kitty.Settings["linux_display_server"] = "wayland";
    home.Programs.Kitty.Settings["window_padding_width"] = 8;
    home.Programs.Librewolf.Profiles["default"].Settings["browser.startup.page"] = 3;
    home.Home.SessionVariables["BROWSER"] = "librewolf";
    home.Xdg.MimeApps.DefaultApplications["text/html"] = ["librewolf.desktop"];
});
var module = NixOsConfiguration.Define(config =>
{
    config.Networking.HostName = "smoke";
    config.Networking.Firewall.AllowedTCPPorts = [22, 443];
    config.Users.Accounts["alex"].IsNormalUser = true;
    config.Environment.SystemPackages = [Packages.Git];
    config.Module.HomeUser("alex", home);
});
NixOutput.Write(args, module.Expression());
CS
"$cli" generate --project module --output module/nixsharp.nix
