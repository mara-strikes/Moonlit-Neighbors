# SeatBot

Protocol bot for rig playtesting without Steam. Joins the modded dedicated
server as a real player (tModLoader hello + mod-sync + join sequence),
moves with packet 13, swings, chats, soaks, logs telemetry.

Run on z270 rig: copy seatbot.py + run.sh to ~/hysteria-rig/, then
`bash ~/hysteria-rig/run.sh`. Fresh world, dusk via server console,
620s soak covers a full night. Server runs under systemd-inhibit.
