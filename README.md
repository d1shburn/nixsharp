NixSharp is a .NET SDK and CLI for writing NixOS and Home Manager configurations in C#. It generates native Nix modules and flakes that run independently of .NET.

- Typed options and package references with IDE autocomplete and XML documentation.
- Reproducible catalogs from locked Nixpkgs and Home Manager inputs, including options from configured third-party modules.
- Multi-host NixOS flakes and both standalone and integrated Home Manager configurations.
- Native module imports, overlays, deferred expressions, and Nix merge priorities.

## Requirements

- .NET 10 SDK to author and generate configurations.
- Nix with flakes support to generate catalogs, evaluate flakes, and build configurations.

## Install from source

Run these commands from the repository root in a POSIX shell.

```sh
repo="$PWD"
dotnet pack src/NixSharp -c Release -o "$repo/artifacts/packages"
dotnet pack src/NixSharp.Cli -c Release -o "$repo/artifacts/packages"
dotnet tool install NixSharp.Cli --tool-path "$repo/artifacts/tools" --source "$repo/artifacts/packages"
export PATH="$repo/artifacts/tools:$PATH"
```

> [!NOTE]
> If the tool launcher can't find .NET on NixOS, run `dotnet --list-runtimes` and set `DOTNET_ROOT` to the path before `/shared/Microsoft.NETCore.App`.

## Examples

### Create a NixOS flake

```sh
nixsharp init "$repo/artifacts/my-config"
cd "$repo/artifacts/my-config"
dotnet restore --source "$repo/artifacts/packages"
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

> [!TIP]
> Use `--home` for a Home Manager catalog when the flake has a `home-manager` input. Use `--configuration` to include options from the named host or standalone profile. For an integrated Home Manager user, use `--nixos-home HOST --user USER`.

### Use Home Manager or an existing NixOS configuration

Use `nixsharp init --home` for a standalone profile. The [Workstations example](examples/Workstations/Program.cs) combines standalone and integrated Home Manager in a multi-host flake.

To adopt NixSharp incrementally, use `nixsharp init --module` and generate with `nixsharp generate --output nixsharp.nix`. Add the generated file to your existing NixOS module's `imports`, as shown in the [ExistingModule example](examples/ExistingModule/configuration.nix).
