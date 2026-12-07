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
When using the NuGet tool, ensure the .NET global tools directory is on your `PATH`. If it cannot find .NET on NixOS, run `dotnet --list-runtimes` and set `DOTNET_ROOT` to the path before `/shared/Microsoft.NETCore.App`.

## Examples

### Create a NixOS flake

```sh
nixsharp init my-config
cd my-config
nixsharp generate
nixsharp check
```

This `Program.cs` installs Git when the merged NixOS configuration enables SSH.

```csharp
using NixSharp;

var ssh = NixOs.Services.OpenSsh.Enable;
var module = new NixModule()
    .Set(NixOs.Networking.HostName, "starter")
    .Set(NixOs.System.StateVersion, "26.05")
    .SetNative(["boot", "isContainer"], Nix.Bool(true))
    .Set(ssh, ssh.Value(true).Default())
    .ConfigureWhen(ssh.Reference,
        NixOs.Environment.SystemPackages.Define([Package.From("git")]));

var flake = new NixFlake("github:NixOS/nixpkgs/nixos-26.05")
    .AddHost("starter", "x86_64-linux", module);
NixOutput.Write(args, flake.Expression());
```

> [!IMPORTANT]
> The starter flake targets a container. On a physical host, import its hardware and boot configuration, remove the container setting, and preserve the host's existing state version.

### Generate typed options

After locking the flake inputs, run this from your configuration project. The resulting `Nixpkgs.g.cs` exposes `NixSharp.Generated.Options` and `Packages`.

```sh
nixsharp sdk x86_64-linux --flake .
```

The catalog uses C# nullable types for supported Nix `nullOr` options and validates literal integer bounds when they are known. Keyed submodule entries take a string key, including keys such as mount paths and usernames. Nix merges string definitions using the option's original rules.

```csharp
using NixSharp;
using NixSharp.Generated;

var limit = Options.Boot.Loader.SystemdBoot.ConfigurationLimit;
var module = new NixModule()
    .Set(limit, limit.Value(null))
    .Set(Options.FileSystems.Entry.Options("/"), ["noatime"]);
```

> [!TIP]
> Use `--home` for a Home Manager catalog when the flake has a `home-manager` input. Use `--configuration` to include options from the named host or standalone profile. For an integrated Home Manager user, use `--nixos-home HOST --user USER`.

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
