{
  description = "NixSharp CLI for authoring NixOS and Home Manager configurations in C#";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/dd3cfcafd3168dacca0c76edcb40f60247041ade";

  outputs =
    { nixpkgs, ... }:
    let
      systems = [
        "x86_64-linux"
        "aarch64-linux"
      ];
    in
    {
      devShells = nixpkgs.lib.genAttrs systems (
        system:
        let
          pkgs = nixpkgs.legacyPackages.${system};
        in
        {
          default = pkgs.mkShell {
            packages = [ pkgs.dotnet-sdk_10 ];
            DOTNET_ROOT = "${pkgs.dotnet-sdk_10}/share/dotnet";
          };
        }
      );

      packages = nixpkgs.lib.genAttrs systems (
        system:
        let
          pkgs = nixpkgs.legacyPackages.${system};
          inherit (pkgs) lib;
          sdk = pkgs.dotnet-sdk_10;
          nixsharp = pkgs.buildDotnetModule {
            pname = "nixsharp";
            version = "0.2.0";
            src = lib.fileset.toSource {
              root = ./.;
              fileset = lib.fileset.unions [
                ./Directory.Build.props
                ./global.json
                ./README.md
                (lib.fileset.fromSource (
                  lib.cleanSourceWith {
                    src = ./src;
                    filter =
                      path: _:
                      !(builtins.elem (baseNameOf path) [
                        "bin"
                        "obj"
                      ]);
                  }
                ))
              ];
            };
            projectFile = "src/NixSharp.Cli/NixSharp.Cli.csproj";
            nugetDeps = [ ];
            dotnet-sdk = sdk;
            # The CLI invokes dotnet run to compile configuration projects.
            dotnet-runtime = sdk;
            executables = [ "nixsharp" ];
            postInstall = ''
              mv "$out/lib/nixsharp/NixSharp.Cli" "$out/lib/nixsharp/nixsharp"
            '';
            meta = {
              description = "Author NixOS and Home Manager configurations in C#";
              homepage = "https://github.com/d1shburn/nixsharp";
              license = lib.licenses.mit;
              mainProgram = "nixsharp";
              platforms = systems;
            };
          };
        in
        {
          inherit nixsharp;
          default = nixsharp;
        }
      );
    };
}
