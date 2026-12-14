# SeatBot

Protocol bot for rig playtesting without Steam. Joins the modded dedicated
server as a real player (tModLoader hello + mod-sync + join sequence),
moves with packet 13, swings, chats, soaks, logs telemetry.

Run on z270 rig: copy seatbot.py + run.sh to ~/hysteria-rig/, then
`bash ~/hysteria-rig/run.sh`. Fresh world, dusk via server console,
620s soak covers a full night. Server runs under systemd-inhibit.

## Earned-progression compat stages (#64)

`HYSTEST_EARNED=1` on the server: harness does not set progression
flags. Eye of Cthulhu, Wall of Flesh, and Plantera are spawned and
killed in sequence (vanilla death code sets boss/hardmode/Plantera
flags, boss-kill attention is earned through OnKill), clock runs x60
rig speed, each stage waits for a real probe/raid cycle, kills the
raid squad, and logs payout coins, era, capability multiplier with
the highest-value modded item in the stack, mod list, and exception
count (`[HYSTEST] earned ...`, ends `HARNESS DONE`). Run against the
compat save (`-tmlsavedirectory ~/hysteria-rig/compat-save`) with a
fresh world; SeatBot joins as the player. QoL client UI still cannot
be exercised headless.
