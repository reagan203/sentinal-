## Task id and summary

<!-- e.g. PL-07: OTLP log and span ingest. One or two sentences. -->

## What is real / what is still fake

- Real:
- Still fake (and the Sentinel:Adapters switch that controls it):

## Tests added (ids)

<!-- e.g. PL-T06, PL-T07, CT-08 -->

## How to verify (PowerShell)

```powershell
dotnet build Sentinel.sln -warnaserror
dotnet test --filter "Id=PL-T06"
```

## Shared folders touched (Contracts/Domain/fixtures/contracts: yes/no)

- [ ] No
- [ ] Yes, which and why:
