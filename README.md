# StashScanner

StashScanner is a Windows companion for Escape from Tarkov. It reads your game screen locally to flag ammo to keep or sell, show item values, and read trader restock timers. Track Collector items and Kappa tasks in separate PvP and PvE checklists, and use a hotkey to see which items you still need while in raid.

## Build from source

The build guide covers the .NET SDK, compiling on Windows, and running a startup check. [Build StashScanner](BUILDING.md)

## Data and privacy

Screen recognition runs on the captured pixels on your PC. Settings, progress, caches, and diagnostic exports are local. The desktop app requests item and ammunition metadata from tarkov.dev, Goons reports from the Goons tracker, and update metadata from stashscanner.com. Optional full-resolution item recognition downloads a versioned, checksum-verified image archive. [Third-party credits](StashLens/Assets/ThirdParty/NOTICES.md)

`StashLens` contains the WPF application. `StashLens.Core` contains the reusable recognition, catalogue, and update logic. Game imagery and third-party components retain their respective rights and licenses.
