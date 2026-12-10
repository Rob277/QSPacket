# Node command reference

This file is generated from the command server. Do not edit it by hand.

`HELP` at the node prompt prints exactly the list below. The `Apps:` line
depends on your configuration: it names the aliases you gave your applications
(BBS, chat, RMS and so on), so the line in this file is a placeholder.

BBS commands and forwarding commands have their own table in the README.

```
Commands:
  I            node information
  N            list NET/ROM nodes
  R            list routes
  P            list ports
  MH [port]    stations recently heard
  L            connected links
  U            stations using the node
  S            node status
  C <call>     connect; C <port> <call> forces that port
Apps: <the aliases you configure>
  B            connect to the BBS, if one is configured
  CHAT         join the chat room, if one is configured
  FWD <call>   forward pending mail to a BBS peer
  FWDADD/DROP/LIST/FWDALL   forwarding peers
  HFCALL <call>   Winlink exchange over ARDOP (HF)
  CMSTEST         Test the Winlink CMS login without sending mail
  LOOKUP <call> licence class and location
  LICCHECK <call> <port>   whether a callsign may use a port
  PASSWORD     identify as sysop
  ASK <text>   plain-English assistant
  CONFIRM      confirm the assistant's action
  BYE          disconnect
```

To regenerate it after a command change, run the test with the write flag set,
then commit the file:

```
QSPACKET_WRITE_DOCS=1 dotnet test tests/QSPacket.Core.Tests --filter CommandsDoc
```
