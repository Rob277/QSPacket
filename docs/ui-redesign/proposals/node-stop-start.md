# Proposal: a Stop node and Start node command

Status: **proposal only**. It changes the node's lifetime, which the
`ui/visual-appeal` branch is not allowed to do. It belongs on `main`, as its
own change, with the reviewer's OK.

## What exists now

The node starts once, at application start (`MainWindowViewModel.StartAsync`),
and stops only when the window closes. Nothing in the window closes a port on
purpose. File → Reload configuration stops and restarts everything as one
action, but it reads the configuration again and keeps no "stopped" state.

## Why a Stop command is a bigger change than it looks

Stopping is not "close the ports". It drops work that cannot be resumed:

- **Live sessions.** Every connected station loses its link without warning.
  A session in the middle of a file transfer is lost, and the station at the
  other end sees a carrier that simply disappears.
- **Forwarding in progress.** Queued mail that is being sent to a peer is cut
  off. The message stays queued, but the peer may have half of it.
- **The HF gateway and the mailbox.** They hold files and sockets; they need
  the same orderly stop that the reload path already does.
- **Safe mode.** A stop that does not clear the clean-shutdown marker would
  make the next start come up in safe mode.

So a Stop command needs a confirmation that names what it will drop, not a
"are you sure" box.

## What the proposal asks for

1. **One confirmation, built from the state.** Before stopping, list:
   - the number of live sessions, by call sign;
   - whether forwarding is running and how many messages are in flight;
   - whether the HF gateway or the mailbox is busy.

   If all three are empty, stop without asking: a quiet node is not worth a
   dialog. The confirm button says "Stop node", never "OK".

2. **A stopped state that is real.** Today `IsRunning` is false only before
   `StartAsync` finishes and during a reload, so a Stopped card cannot be
   seen. With a Stop command it becomes a lasting state, and the Dashboard can
   show it: ports from the configuration, the word "Stopped", a grey ring, and
   a Start node button. No port is red, because none of them failed.

3. **Start is the same path a reload uses.** `StartPortsAsync` already builds
   the host from the configuration in memory. Start node must not read the
   configuration again, so a stopped node comes back as the node it was.

4. **Menu and card agree.** Node → Stop node and Node → Start node, with the
   same commands the Stopped card uses, and both enabled only in their state.

## What is in this branch instead

Nothing. The branch had a first version of this, and it was taken out: the
commands had no confirmation, and the Stopped card could not be reached. What
stays is the readiness checklist and the Not-configured card, which only
describe states the existing runtime can be in.
