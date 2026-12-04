# Sandbox test fixture (PL-17)

A buildable stand-in for Dev 3's `demo/PaymentsApi`, used by the real sandbox tests (CT-06, PL-T30..PL-T32) until
the real app exists. The tests build a throwaway git repository from two layers:

1. `fixtures/inc-1042/repo/files/**`: the PaymentsApi source at v1.4.2 (shared golden fixture, unchanged).
2. `tests/fixtures/sandbox-payments/demo/**`: the solution, project files, lock files and tests around it.

| File | Purpose |
|---|---|
| `demo/PaymentsApi/tests/.../PaymentProcessorTests.cs` | `ProcessPayment_200Payments_PoolReturnsToZero`: with the leak flag on, 200 payments must not exhaust a 10-connection pool. Fails at v1.4.2, passes with `fixtures/inc-1042/repo/expected-fix.diff`. |
| `demo/PaymentsApi/tests/.../SandboxProbeTests.cs` | Tries `https://api.nuget.org` and passes only when that fails (no internet, PL-T32). |
| `wrong-fix.diff` | Changes only a comment: the regression test still fails (PL-T31). |

The `demo/PaymentsApi` folder is self-contained (its own `Directory.Build.props`, `Directory.Packages.props` and
`global.json`), as the sandbox image and the payments-cd Docker build both expect.

Rebuild the lock files after changing a package:

```powershell
$t = Join-Path $env:TEMP sbx-lock; Remove-Item -Recurse -Force $t -ErrorAction SilentlyContinue
Copy-Item -Recurse tests\fixtures\sandbox-payments\demo $t\demo
Copy-Item -Recurse fixtures\inc-1042\repo\files\demo\PaymentsApi\src\Services $t\demo\PaymentsApi\src\
dotnet restore $t\demo\PaymentsApi\PaymentsApi.sln --force-evaluate
Copy-Item $t\demo\PaymentsApi\src\packages.lock.json tests\fixtures\sandbox-payments\demo\PaymentsApi\src\
Copy-Item $t\demo\PaymentsApi\tests\PaymentsApi.Tests\packages.lock.json tests\fixtures\sandbox-payments\demo\PaymentsApi\tests\PaymentsApi.Tests\
```
