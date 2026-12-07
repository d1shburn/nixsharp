{ pkgs, ... }:
{
  imports = [ ./nixsharp.nix ];
  boot.isContainer = true;
  system.stateVersion = "26.05";
  environment.systemPackages = [ pkgs.hello ];
}
