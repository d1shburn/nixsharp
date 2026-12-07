NixSharp is a .NET SDK and CLI for writing NixOS and Home Manager configurations in C#. It generates native Nix modules and flakes that run independently of .NET.

- Typed options and package references with IDE autocomplete and XML documentation.
- Reproducible catalogs from locked Nixpkgs and Home Manager inputs, including options from configured third-party modules.
- Multi-host NixOS flakes and both standalone and integrated Home Manager configurations.
- Native module imports, overlays, deferred expressions, and Nix merge priorities.

## Requirements

- Nix with flakes support for the native package, catalog generation, and Nix builds.
- .NET 10 SDK when using NuGet. The native package includes the SDK and runtime.

## Install on NixOS

```sh
nix run github:d1shburn/nixsharp
nix profile install github:d1shburn/nixsharp
```

The package supports `x86_64-linux` and `aarch64-linux`. NixSharp configures .NET automatically when it runs.

For declarative installation, add the flake input.

```nix
inputs.nixsharp.url = "github:d1shburn/nixsharp";
```

Pass `inputs` to your NixOS modules via `specialArgs`, or to your Home Manager modules via `extraSpecialArgs`. Use the following in a NixOS module.

```nix
{ inputs, pkgs, ... }: {
  environment.systemPackages = [
    inputs.nixsharp.packages.${pkgs.stdenv.hostPlatform.system}.default
  ];
}
```

Use `home.packages` for the same package in a Home Manager module. For Home Manager integrated into NixOS, pass the inputs via `home-manager.extraSpecialArgs`.

## Install via NuGet

Install the CLI globally.

```sh
dotnet tool install --global NixSharp.Cli --version 0.2.0
```

For an existing .NET project, add the SDK directly.

```sh
dotnet package add NixSharp --version 0.2.0
```

> [!NOTE]
> When using the NuGet tool, ensure the .NET global tools directory is on your `PATH`. If it cannot find .NET on NixOS, run `dotnet --list-runtimes` and set `DOTNET_ROOT` to the path before `/shared/Microsoft.NETCore.App`.

## Examples

### Create a NixOS flake

```sh
nixsharp init my-config
cd my-config
nixsharp generate
nixsharp check
```

> [!IMPORTANT]
> The starter flake targets a container. On a physical host, import its hardware and boot configuration, remove the container setting, and preserve the host's existing state version.

### Generate typed options

After locking the flake inputs, run this from your configuration project. The catalog exposes `NixOsConfiguration`, `Options`, and `Packages` in `NixSharp.Generated`.

```sh
nixsharp sdk x86_64-linux --flake .
```

```csharp
using NixSharp;
using NixSharp.Generated;

var common = NixOsConfiguration.Define(config =>
{
    config.Environment.SystemPackages = [Packages.Git];
    config.Services.OpenSsh.Enable = true;
});

var host = NixOsConfiguration.Define(config =>
{
    config.Module.Import(common);
    config.Networking.HostName = "workstation";
    config.Users.Accounts["alex"].IsNormalUser = true;
    config.FileSystems["/"].Options = ["noatime"];
    config.Boot.Loader.SystemdBoot.ConfigurationLimit = null;
});
```

Repeated assignment updates a value within the same C# module. Imported modules remain separate definitions and Nix merges them normally. Use `config.Module` with `Options` for priorities, deferred values, and native expressions. Existing Fluent code can keep using the same descriptors.

> [!TIP]
> Use `--home` to generate `HomeConfiguration` from a flake with a `home-manager` input. Select `--configuration` to include options from a named host or standalone profile, or use `--nixos-home HOST --user USER` for an integrated user.

### Use Home Manager or an existing NixOS configuration

Use `nixsharp init --home` for a standalone profile. The [Workstations example](https://github.com/d1shburn/nixsharp/blob/main/examples/Workstations/Program.cs) combines standalone and integrated Home Manager in a multi-host flake.

To adopt NixSharp incrementally, use `nixsharp init --module` and generate with `nixsharp generate --output nixsharp.nix`. Add the generated file to your existing NixOS module's `imports`, as shown in the [ExistingModule example](https://github.com/d1shburn/nixsharp/blob/main/examples/ExistingModule/configuration.nix).

### Pass a source input to a module

`SourceInput` emits `flake = false`. Declare a module argument with `module.Argument("assets")` and pass its value via the host's `specialArgs`.

```csharp
var assets = module.Argument("assets");
var assetsPath = OptionTypes.String("environment", "variables", "APP_ASSETS");
module.Set(assetsPath, assetsPath.Expression(
    Nix.Apply(Nix.Var("toString"), Nix.Select(assets, "outPath"))));

var flake = new NixFlake("github:NixOS/nixpkgs/nixos-26.05")
    .SourceInput("assets", "path:./assets")
    .AddHost("starter", "x86_64-linux", module,
        specialArgs: [Nix.Bind("assets", Nix.Select(NixScope.Inputs, "assets"))]);
```

Use `homeSpecialArgs` for integrated Home Manager and `extraSpecialArgs` with `AddHome` for standalone profiles. Use `ProvideArgument` for lazy `_module.args` values that are needed after imports are resolved.

### Configure keyed settings

```csharp
var home = HomeConfiguration.Define(home =>
{
    var kitty = home.Programs.Kitty;
    kitty.Enable = true;
    kitty.Settings["linux_display_server"] = "wayland";
    kitty.Settings["hide_window_decorations"] = true;
    kitty.Settings["window_padding_width"] = 8;

    home.Programs.Librewolf.Profiles["default"].Settings["browser.startup.page"] = 3;
    home.Home.SessionVariables["BROWSER"] = "librewolf";
    home.Xdg.MimeApps.DefaultApplications["text/html"] = ["librewolf.desktop"];
});
```

Mixed options accept `NixData` literals. Use `NixData.List` and `NixData.Map` for nested data, or `NixData.Deferred` for a native expression. For priorities on typed options, use `config.Module.SetDefault`, `SetForce`, or `SetOverride`.

## Reproducible configuration

Commit `flake.lock`, the generated Nix files, and your configuration project's `packages.lock.json`. Use `nix develop` in the NixSharp checkout for the pinned SDK and `dotnet restore --locked-mode` to verify NuGet dependencies.

Update inputs with `nix flake update`, regenerate the catalogs and modules, then review the changes. In CI, repeat the same `nixsharp sdk` and `nixsharp generate` commands with `--verify` to detect stale outputs.

> [!NOTE]
> A checkout with the generated Nix files can be installed from a NixOS ISO with `nixos-install --flake` after updating its native hardware configuration. Evaluation and installation use the generated Nix and its locked inputs. .NET is needed only to author and regenerate the configuration.
