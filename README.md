# ReVerse Bots

Bots for the ReVerse relay and server. They join a passcode lobby or a public match, play survivors and
creatures, and stay for the host's next match. They need no copy of the game and no Steam account.

- Up to 20 bots, five skill levels: easy, normal, hard, expert, nightmare.
- Every survivor: Leon, Claire, HUNK, Jill, Chris, Ada, Umber Eyes, Canine, Lobo, Night Howl and Tundra.
- They use both abilities of their character, pick up items and turn into creatures.
- Maps: R.P.D., Baker House, Village, and the Village Square mod. On any other map they shoot but do not walk.

## Play with bots

Download `ReVerse.Bot-win-x64.zip` from the Releases page and unpack it.

**With the relay (easiest).** Put `ReVerse.Bot.exe` into the folder of the relay, next to `Relay.Avalonia.exe`, and start the relay. Its Bots tab
adds, changes and removes bots. The relay needs to be a version that has this tab.

**Alone.** Start `ReVerse.Bot.exe`. It asks for

1. the address of the server, for example `http://10.0.0.5:6080`,
2. the API key of the server, if it has one: only the owner of the server can give it to you,
3. how many bots and how good they are,
4. the passcode of your lobby, or `public` for public matches.

While the bots are in, type `2 Ada` to give bot 2 another character, `add 2`, `remove 2`, `list` or `quit`.

Good to know:

- The game's lobby holds 6 players. Bots that do not fit report that the lobby is full.
- In public matches the bots take the places that people leave free. At least one person has to search, and the server has to
  support it; an older one is reported as such.
- During a match, a new character counts from the next match on.
- Take bots out between matches. If one leaves in the middle, the game can show "connection lost" to the players.
- The program is not signed, so Windows may warn at the first start ("More info", "Run anyway"). If you prefer, build it
  yourself as described below.

`ReVerse.Bot.exe --help` lists the options for the command line.

## Use the bots from another program

### As a process

Start `ReVerse.Bot.exe --serve`. It speaks UTF-8 JSON over standard input and output, one object per line.

| Direction | Message |
|---|---|
| from the bots, first | `{"type":"hello","protocol":1,"publicMatches":true,"maxBots":20,"characters":[{"id":"ada","name":"Ada","tested":true}],"skills":["Easy"]}` |
| from the bots, at every change | `{"type":"bots","bots":[{"number":1,"skill":"Hard","character":"ada","nextCharacter":"leon","state":"Match","problem":"None","detail":null}]}` |
| from the bots, once per command | `{"type":"done","id":1,"error":null}` |
| to the bots | `{"id":1,"command":"add","server":"http://10.0.0.5:6080","apiKey":"","passcode":"5279","count":3,"skill":"Hard","characters":["ada","leon"]}` |
| to the bots | `{"id":2,"command":"setCharacter","number":1,"character":"leon"}` |
| to the bots | `{"id":3,"command":"remove","number":1}` and `{"id":4,"command":"removeAll"}` |

- `"public":true` instead of a passcode sends the bots to public matches.
- The list of bots is always complete. The names of states and problems are in `src/ReVerse.Bots/BotCatalog.cs`.
- When the input ends, the bots leave and the program ends.

### As a .NET library

`src/ReVerse.Bots` depends only on Bouncy Castle and contains the maps. `BotLobby` and `BotCatalog` are its public part.

```csharp
await using var lobby = new BotLobby(new() { Server = new("http://10.0.0.5:6080"), ApiKey = "", Passcode = "5279" });
lobby.Changed += bot => Console.WriteLine($"{bot.Number}: {bot.Status.State}");
lobby.Add(3, skill: BotSkill.Hard);
lobby.Bots[1].SetCharacter("ada");
await lobby.Bots[2].LeaveAsync();
```

`Changed` comes from the threads of the bots. `Passcode = null` means public matches. Two programs that run bots on one PC at
the same time need different `Identity` texts.

## Build and test

Needs the .NET 10 SDK.

```powershell
dotnet run --project tests/ReVerse.Bots.Tests -c Release
.\Publish-Windows.ps1
```

The tests check the connection, walk routes on every map and simulate matches with every skill level and character. They need
neither a server nor the game. With `-- --score` they print the points per match for every level instead. A change to the lobby or the connection should also be tried in a real lobby.

A release is made by pushing a tag such as `v1.0.0`.

## License

MIT, see [LICENSE](LICENSE). This is an unofficial project and not affiliated with or endorsed by CAPCOM.
