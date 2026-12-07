{ flakeRef, system, fromConfig ? false, home ? false, homeRef ? null, configuration ? null, nixosHome ? null }:
let
  flake = builtins.getFlake flakeRef;
  nixpkgs = if fromConfig then flake.inputs.nixpkgs else flake;
  homeManager =
    if homeRef != null then builtins.getFlake homeRef
    else flake.inputs.home-manager or (throw "The flake needs an input named home-manager.");
  pkgs = import nixpkgs.outPath { inherit system; config.allowAliases = false; };
  inherit (nixpkgs) lib;
  optionTree =
    if nixosHome != null then
      flake.nixosConfigurations.${nixosHome}.options.home-manager.users.type.getSubOptions []
    else if configuration != null then
      (if home then flake.homeConfigurations else flake.nixosConfigurations).${configuration}.options
    else if home then
      (homeManager.lib.homeManagerConfiguration {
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
  options = builtins.map (option: {
    path = option.loc;
    inherit (option) type;
    description =
      if builtins.isString option.description then option.description
      else if builtins.isAttrs option.description && option.description ? text then option.description.text
      else "";
  }) (builtins.filter (option:
    option.visible && !option.internal && !option.readOnly
    && !(builtins.any (segment: lib.hasPrefix "<" segment) option.loc)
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
  homeNarHash = if home then homeManager.narHash or null else null;
  homeRevision = if home then homeManager.rev or null else null;
}
