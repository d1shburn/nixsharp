{ flakeRef, system, fromConfig ? false, home ? false, homeRef ? null, configuration ? null,
  nixosHome ? null, homeUser ? null }:
let
  flake = builtins.getFlake flakeRef;
  nixpkgs = if fromConfig then flake.inputs.nixpkgs else flake;
  homeManager =
    if homeRef != null then builtins.getFlake homeRef
    else flake.inputs.home-manager or null;
  pkgs = import nixpkgs.outPath { inherit system; config.allowAliases = false; };
  inherit (nixpkgs) lib;
  optionTree =
    if nixosHome != null then
      # Inspect the actual user evaluation so options can depend on osConfig,
      # stateVersion, and modules imported for this user.
      let
        extended = flake.nixosConfigurations.${nixosHome}.extendModules {
          modules = [{
            home-manager.sharedModules = [
              ({ options, ... }: {
                options._nixsharpCatalog = lib.mkOption { type = lib.types.raw; internal = true; };
                config._nixsharpCatalog = options;
              })
            ];
          }];
        };
      in extended.config.home-manager.users.${homeUser}._nixsharpCatalog
    else if configuration != null then
      (if home then flake.homeConfigurations else flake.nixosConfigurations).${configuration}.options
    else if home then
      if homeManager == null then throw "The flake needs an input named home-manager."
      else (homeManager.lib.homeManagerConfiguration {
        inherit pkgs;
        modules = [{
          home.username = "nixsharp";
          home.homeDirectory = "/home/nixsharp";
          home.stateVersion = "26.05";
        }];
      }).options
    else
      (lib.nixosSystem {
        inherit system;
        modules = [{ system.stateVersion = lib.trivial.release; }];
      }).options;

  documented = lib.optionAttrSetToDocList optionTree;
  optionPath = option:
    if nixosHome != null && lib.take 3 option.loc == [ "home-manager" "users" homeUser ]
    then lib.drop 3 option.loc
    else option.loc;
  options = builtins.map (option: {
    path = optionPath option;
    inherit (option) type;
    description =
      if builtins.isString option.description then option.description
      else if builtins.isAttrs option.description && option.description ? text then option.description.text
      else "";
  }) (builtins.filter (option:
    option.visible && !option.internal && !option.readOnly
    && !(builtins.any (segment: segment == "*" || segment == "<function body>") (optionPath option))
  ) documented);
  packages = builtins.filter (name:
    let probe = builtins.tryEval (lib.isDerivation pkgs.${name});
    in probe.success && probe.value
  ) (builtins.attrNames pkgs);
in
{
  inherit options packages system;
  inherit (nixpkgs) narHash;
  revision = nixpkgs.rev or null;
  version = lib.version;
  mode = if home then "home" else "nixos";
  homeNarHash = if home && homeManager != null then homeManager.narHash or null else null;
  homeRevision = if home && homeManager != null then homeManager.rev or null else null;
}
