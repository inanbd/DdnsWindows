# DdnsWindows

Keeps your DNS records pointed at your home or office connection, even when its public IP address changes.

DdnsWindows is a small Windows service with a desktop app. The service starts with Windows and works without anyone signed in. The app shows what it is doing and lets you change the settings.

- Updates IPv4 (A) and IPv6 (AAAA) records
- Notices address changes on a timer and as soon as the network reconnects
- Only contacts your DNS provider when something needs to change
- Shows problems in the tray, with an explanation and an automatic retry
- Light and dark themes, following Windows unless you choose one

## Install

You need Windows 10 (version 1809) or later, 64-bit. Download one of these from the [releases page](https://github.com/inanbd/DdnsWindows/releases):

- **`DdnsWindows-x.y.z-setup.exe`** installs everything. Run a newer version over it to upgrade.
- **`DdnsWindows-x.y.z-portable.zip`** has no installer. Unpack it to a permanent folder such as `C:\Program Files\DdnsWindows` and run `Install service.cmd`. Choose a folder that only administrators can change, because the service runs the programs in it. The service cannot run from inside your user folder, so if you start it from there, such as from Downloads, it copies itself to `C:\Program Files\DdnsWindows` first.

The downloads are not code-signed, so Windows may warn you the first time. Choose **More info > Run anyway**, and compare the file with `SHA256SUMS.txt` if you want to be sure.

Then open DdnsWindows, add an account for your DNS provider, and add the hostnames to update. The account window has step-by-step instructions for every provider.

### Updates

The app asks GitHub once a day whether there is a newer release, and tells you if so. You can also choose **Settings > Check for updates**. It never downloads or installs anything by itself.

## Providers

| Provider | You need | IPv6 | Lists your records |
| --- | --- | --- | --- |
| Cloudflare | API token with Zone Read and DNS Edit | Yes | Yes |
| AWS Route 53 | Access key for an IAM user | Yes | Yes |
| DigitalOcean | Access token with `domain:read` and `domain:update` | Yes | Yes |
| GoDaddy | Production API key and secret ¹ | Yes | Yes |
| Namecheap | The domain's Dynamic DNS password | No ² | No |
| DuckDNS | Token | Yes | No |
| No-IP | Username and password, or a DDNS key ³ | Yes | No |
| Dynu | Username and IP update password | Yes | No |
| Other DynDNS2 service | Update URL, username and password | Yes | No |
| Custom URL | Any URL with `{hostname}` and `{ip}` | Yes | No |

¹ GoDaddy does not allow API access for every account.
² Namecheap's Dynamic DNS only supports IPv4.
³ No-IP requires free hostnames to be confirmed by email every 30 days. No client can do that for you.

For providers that list your records, DdnsWindows also checks every hour that nothing else has changed them, and can create missing ones. It keeps settings such as Cloudflare's proxy status and the TTL. If a hostname has several addresses, it leaves them alone and tells you.

### Custom URL

The URL may contain `{hostname}`, `{ip}`, `{type}` (`A` or `AAAA`), `{username}` and `{password}`:

```
https://example.com/update?host={hostname}&ip={ip}&key={password}
```

Put tokens in the password field instead of the URL, so that they are stored encrypted.

## How your address is found

For IPv4, the service asks 1.1.1.1, ipify, icanhazip or Amazon which address a request came from. It only believes a new address once two of them agree.

For IPv6, every device has its own address, so the service uses the one of the computer it runs on. It skips the temporary addresses that Windows uses for browsing. You can switch to the address websites see under **Settings**.

If your provider shares one IPv4 address between customers (carrier-grade NAT), dynamic DNS will work but nobody can connect to you over IPv4. Use IPv6 or a tunnel instead.

## Security

- The service runs as the restricted `LocalService` account.
- Settings are stored in `C:\ProgramData\DdnsWindows`. Only administrators and the service can open that folder.
- Passwords and tokens are also encrypted with the Windows Data Protection API, so a copied file is useless on another computer. The app can replace them but never shows them again.
- Administrators can change the settings, whether or not the app runs elevated. Other users can only see the status.
- The app checks that it is talking to the real service before it sends anything.

Give the credentials you enter no more access than they need, for example a Cloudflare token for a single zone.

## Troubleshooting

The **Activity** tab lists every change and problem. Errors of the service itself are in the Windows Event Viewer under **Windows Logs > Application**, source `DdnsWindows`.

`DdnsWindows.Service.exe` in the installation folder also works from a terminal:

```
DdnsWindows.Service.exe status
DdnsWindows.Service.exe install      (as administrator; repairs the service)
DdnsWindows.Service.exe uninstall    (as administrator)
```

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, for the setup program, [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```
dotnet test
./build.ps1 -Version 1.2.3
```

Everything compiles on Linux and macOS as well, but the service and the app only run on Windows. Pushing a tag such as `v1.2.3` makes GitHub Actions build and publish a release.

| Folder | Contents |
| --- | --- |
| `src/DdnsWindows.Core` | Providers, address detection, update logic, and the protocol between app and service |
| `src/DdnsWindows.Service` | The Windows service and its installation |
| `src/DdnsWindows.App` | The desktop app and tray icon (WPF) |
| `tests` | Unit tests, and a script that tries the finished packages in CI |

### Add a provider

1. Add a class that implements `IDnsProvider` in `src/DdnsWindows.Core/Providers`. `DuckDnsProvider` is a short example.
2. Add it to `ProviderRegistry.CreateDefault`.
3. Add tests to `ProviderTests`.

The app builds the account form and the step-by-step guide from the provider's `Info`, so it needs no changes.

## Licence

[MIT](LICENSE)
