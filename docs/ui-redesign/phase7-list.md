# Phase 7 list — checks a screen must do

These are the checks no headless test can prove. Each one needs a person and a
window. They are listed for Windows and Linux, and each is done when the step
gives the result written under it.

## 1. A window clicked again comes forward, and no duplicate opens

**Where:** the sidebar rows Mailbox, Forwarding, Statistics, Map, Log, Setup and
About; also their View or Help menu entries.

**Windows:** open the main window, then click **Log ↗** in the sidebar. Click
**Ctrl+1** so the Dashboard comes to the front. Click **Log ↗** again.

**Linux:** the same steps, with the same window manager.

**Result:** one Log window, in front after the second click. The task bar does
not show a second Log window. Repeat for Forwarding, Statistics, Map, Setup and
About.

**Why no test:** `Activate()` asks the window manager for the front, and the
headless platform has no window manager. A test can prove no second window was
made; it cannot prove the first one came forward.

## 2. The mailbox opens once, and its second click brings it forward

**Where:** the sidebar row **Mailbox ↗** and View → Mailbox.

**Windows:** start the node with the BBS on and a running BBS session. Click
**Mailbox ↗**. Click the console workspace (`Ctrl+2`), then click **Mailbox ↗**
again.

**Linux:** the same steps.

**Result:** one mailbox window, in front after the second click. With the BBS
off, the click says the mailbox is not open, and no window appears.

**Why no test:** the mailbox window only opens while a BBS is running, and a
headless test has no BBS session to open it.
