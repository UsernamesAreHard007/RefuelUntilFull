# Refuel Until Full (AuroraPatch mod)

**Targets Aurora C# 3.3.1.** (Hard-coded to 3.3.1 obfuscated member names; version 1.0.x targeted 2.7.1 and is not compatible with 3.3.1.)

Adds two fleet orders that behave like Aurora's standard refuel orders, but **only complete once every ship in the fleet is full**—the same idea as *Load All Minerals Until Full*:

| New Order | Based On | Offered When |
|---|---|---|
| **Refuel from Colony Until Full** | *Refuel from Colony* (`7`) | Colony with refuelling capacity |
| **Refuel from Stationary Tankers Until Full** | *Refuel from Stationary Tankers* (`210`) | Destination is a stationary fleet with tankers |

Both sit directly beneath their vanilla counterparts in the order list (`DisplayOrder` `551` and `556`), and neither asks for a fuel quantity—they always fill to capacity.

> [!CAUTION]
> **Do not report bugs on a modded save file.** Never submit bug reports to the Aurora developer using a save file created or played with this (or any other) mod installed.

## What problem it solves

In vanilla Aurora, both refuel orders end the moment the source runs dry—whether that is a colony with an empty fuel stockpile or a tanker / fuel harvester station that is momentarily drained—leaving fleets to move on half-empty. With these orders, the fleet stays put and keeps topping up as fuel becomes available (from colony refineries, harvester production, or a tanker being refilled), completing only once every ship hits its fuel capacity. Delete the order to cancel it early[cite: 14, 15].

## Install

1. Ensure **AuroraPatch** is already installed in your Aurora folder (providing `AuroraPatch.exe` and `0Harmony.dll`).
2. Download the release `.zip` and extract it into `<Aurora>\Patches\` so that `RefuelUntilFull.dll` sits inside `<Aurora>\Patches\RefuelUntilFull\`.
3. Launch Aurora via `AuroraPatch.exe` and check `AuroraPatch.log` for:
   ```text
   [RefuelUntilFull] Active. "Refuel from Colony Until Full" (id 331224606): Enabled | "Refuel from Stationary Tankers Until Full" (id 231218432): Enabled
   ```[cite: 14, 15, 16]

## Building from source

If you prefer to compile the mod yourself:

1. Ensure the **.NET Framework 4.8 targeting pack** and **.NET SDK** are installed.
2. Open a terminal in the project folder and run:
   ```powershell
   dotnet build -c Release -p:AuroraRoot="C:\Path\To\Aurora"
