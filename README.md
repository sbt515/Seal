# Seal

**Network health check for this PC.** A Windows desktop app that shows the link you are on, how fast it is, who is on the local subnet, and which ports are in use.

Checks stay on this machine. The speed test talks to Cloudflare, and the overview looks up the public address.

## Pages

| Page | What you get |
|------|----------------|
| **Overview** | Ping to the router and to the internet, negotiated link speed, traffic already on the wire, and the adapter carrying that path |
| **Adapters** | Every network device on this PC, the speed it can do, and the speed it has negotiated. Wi-Fi rows include SSID, band, channel, signal, and security |
| **Speed** | Hardware maximum, negotiated link, and a short download/upload test. Quick and standard runs are both available |
| **Devices** | Neighbors this PC has talked to recently, plus a subnet scan for quieter devices. Vendor names come from the bundled OUI list |
| **Ports** | Listening ports and established connections, with the process that owns each one |

F5 refreshes the census. **Copy summary** puts a text report on the clipboard.

## Requirements

- Windows 10 version 1809 or later
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Run

From the repository root:

```powershell
dotnet run --project src/Seal/Seal.csproj
```

Or open `Seal.slnx` in Visual Studio and start the Seal project.
