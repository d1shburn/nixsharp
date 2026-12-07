{ pkgs, ... }:
{
  # Evaluation-friendly container configuration.
  boot.isContainer = true;
  system.stateVersion = "26.05";
  users.users.alex.isNormalUser = true;
  environment.systemPackages = [ pkgs.hello ];
}
