#!/bin/bash
# SeatBot v2 full-night soak: fresh world, dusk via server console, bot soaks night.
set -u
cd ~/hysteria-rig/tml
rm -f /tmp/seatbot-fresh.wld /tmp/seatbot-fresh.twld tModLoader-Logs/server.log /tmp/seatbot.fifo
mkfifo /tmp/seatbot.fifo
timeout 900 systemd-inhibit --what=sleep:idle --why=hysteria-seatbot --mode=block \
  ~/hysteria-rig/dotnet/dotnet tModLoader.dll -server -tmlsavedirectory ~/hysteria-rig/save \
  -world /tmp/seatbot-fresh.wld -autocreate 1 -port 7787 \
  < /tmp/seatbot.fifo > ~/hysteria-rig/seatbot-server.log 2>&1 &
SRV=$!
exec 3>/tmp/seatbot.fifo
for i in $(seq 1 60); do sleep 2; grep -q "Listening on port" ~/hysteria-rig/seatbot-server.log && break; done
grep -E "Listening|Server started" ~/hysteria-rig/seatbot-server.log | tail -3
python3 ~/hysteria-rig/seatbot.py 7787 620 > ~/hysteria-rig/seatbot.log 2>&1 &
BOT=$!
sleep 25
echo "dusk" >&3; echo "sent console: dusk"
wait $BOT; echo "bot exit $?"
echo "exit" >&3; sleep 3
kill $SRV 2>/dev/null; sleep 3
for p in $(pgrep -f tModLoader[.]dll); do kill $p; done
sleep 2; pgrep -f tModLoader[.]dll || echo no-server-running
cp tModLoader-Logs/server.log ~/hysteria-rig/seatbot-tml-server.log 2>/dev/null
echo "=== BOT TELEMETRY ==="; grep -E "TELEMETRY|CHAT|WORLDTIME|spawned|closed" ~/hysteria-rig/seatbot.log | tail -40
echo "=== SERVER ==="; grep -E "SeatBot|HYST|ANNOUNCE|Exception|ERROR|joined|left" ~/hysteria-rig/seatbot-server.log ~/hysteria-rig/seatbot-tml-server.log 2>/dev/null | tail -40
