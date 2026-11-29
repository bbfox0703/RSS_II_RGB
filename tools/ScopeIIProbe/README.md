# ScopeIIProbe

The hardware probe that settled the protocol. It is not part of the solution or of a package.

It loads the `hidapi.dll` of the OpenRGB clone, so clone that first:

```powershell
.\vendor\update_vendors.ps1
dotnet run --project tools/ScopeIIProbe
```
