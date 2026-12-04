# Script tests (bats)

`smoke.bats` is PL-T24. It checks the running PaymentsApi stacks, so deploy them first (`scripts/up-all.ps1`).

Run it in WSL2 Ubuntu, which has Docker through Docker Desktop's WSL integration:

```bash
sudo apt-get install -y bats
cd /mnt/c/Users/reagan/projects/personal/sentinal
bats tests/scripts/smoke.bats
```

Or from PowerShell: `wsl -d Ubuntu-24.04 -- bats tests/scripts/smoke.bats`.
