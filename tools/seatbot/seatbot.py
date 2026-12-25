#!/usr/bin/env python3
"""SeatBot v2: Terraria/tModLoader protocol bot for Moonlit Hysteria rig tests.
Joins modded dedicated server, moves (packet 13), swings weapon, chats,
soaks, logs telemetry (announces, world time, packet counts). No Steam."""
import socket, struct, time, collections, sys, math, re, os
T0=time.time()
def log(*a): print(f"[{time.time()-T0:7.1f}s]",*a,flush=True)
def enc_str(s):
    b=s.encode(); out=b''; n=len(b)
    while n>=0x80: out+=bytes([(n&0x7f)|0x80]); n>>=7
    return out+bytes([n])+b
def pkt(t,payload=b''): return struct.pack('<H',len(payload)+3)+bytes([t])+payload
packet_buffer=bytearray()
def read_pkt(s,timeout=15):
    # Preserve partial frames across timeouts; one deadline per packet.
    deadline=time.monotonic()+timeout
    def fill(size):
        while len(packet_buffer)<size:
            remaining=deadline-time.monotonic()
            if remaining<=0: raise TimeoutError('packet deadline')
            s.settimeout(remaining)
            c=s.recv(min(65536,size-len(packet_buffer)))
            if not c: raise EOFError('socket closed')
            packet_buffer.extend(c)
    fill(2)
    ln=struct.unpack_from('<H',packet_buffer)[0]
    if ln<3: raise ValueError('invalid packet size')
    fill(ln)
    data=bytes(packet_buffer[2:ln]); del packet_buffer[:ln]
    return data[0],data[1:]
class R:
    def __init__(self,b): self.b=b; self.i=0
    def i32(self): v=struct.unpack_from('<i',self.b,self.i)[0]; self.i+=4; return v
    def i16(self): v=struct.unpack_from('<h',self.b,self.i)[0]; self.i+=2; return v
    def u8(self): v=self.b[self.i]; self.i+=1; return v
    def s(self):
        n=0; shift=0
        while True:
            c=self.u8(); n|=(c&0x7f)<<shift; shift+=7
            if not c&0x80: break
        v=self.b[self.i:self.i+n].decode(errors='replace'); self.i+=n; return v
    def bytes(self,n): v=self.b[self.i:self.i+n]; self.i+=n; return v
def printable(p):
    txt=''.join(chr(c) if 32<=c<127 else ' ' for c in p)
    return re.sub(r'\s+',' ',txt).strip()
def protocol_selftest():
    # Script-local fixtures: timeout midway through a header, then payload.
    class FakeSocket:
        def __init__(self, chunks): self.chunks=list(chunks)
        def settimeout(self, seconds): assert seconds>0
        def recv(self, n):
            chunk=self.chunks.pop(0)
            if isinstance(chunk, Exception): raise chunk
            assert len(chunk)<=n
            return chunk
    fake=FakeSocket([b'\x05',socket.timeout(),b'\x00',b'\x17a',socket.timeout(),b'b'])
    for _ in range(2):
        try: read_pkt(fake)
        except TimeoutError: continue
        raise AssertionError('expected partial packet timeout')
    assert read_pkt(fake)==(23,b'ab') and not packet_buffer
    try: read_pkt(FakeSocket([b'\x02\x00']))
    except ValueError: print('PASS partial header/payload retained; invalid length refused'); return
    raise AssertionError('invalid packet length accepted')
if sys.argv[1:]==['--protocol-selftest']:
    protocol_selftest(); sys.exit(0)
PORT=int(sys.argv[1]) if len(sys.argv)>1 else 7787
DUR=int(sys.argv[2]) if len(sys.argv)>2 else 620
s=socket.create_connection(('127.0.0.1',PORT),timeout=10)
counts=collections.Counter(); announces=[]; times=[]
def note(t,p):
    counts[t]+=1
    if t==82:
        txt=printable(p)
        if len(txt)>8:
            announces.append((round(time.time()-T0,1),txt)); log('CHAT/ANNOUNCE',txt[:220])
    if t==7:
        try:
            tm=R(p).i32(); times.append(tm); log('WORLDTIME',tm)
        except Exception: pass
def recv_until(want,timeout=25):
    end=time.time()+timeout
    while time.time()<end:
        t,p=read_pkt(s,max(1,end-time.time())); note(t,p)
        if t in want: log(f'recv WANT type={t} len={len(p)}'); return t,p
    raise TimeoutError(want)
s.sendall(pkt(1,enc_str('tModLoader v2026.10.3.1!2026.10.3'))); log('sent hello')
t,p=recv_until({251,2,3})
if t==251:
    r=R(p); n=r.i32(); log('SyncMods count',n)
    for _ in range(n):
        name=r.s(); ver=r.s(); h=r.bytes(20).hex(); cc=r.i32()
        log(f' mod {name} {ver} configs={cc}')
        for _ in range(cc): log('  config',r.s(),r.s()[:160])
    s.sendall(pkt(251)); log('sent 251 mods-ok')
    t,p=recv_until({3,2})
who=p[0]; log('LoadPlayer who=',who)
payload=bytes([who,0,0])+enc_str('SeatBot')+bytes([0,0,0,0])+bytes([255,215,175]*7)+bytes([0,0,0])
s.sendall(pkt(4,payload)); log('sent PlayerInfo SeatBot')
s.sendall(pkt(68,enc_str('00000000-0000-0000-0000-000000000001')))
s.sendall(pkt(16,bytes([who])+struct.pack('<hh',100,100)))
s.sendall(pkt(42,bytes([who])+struct.pack('<hh',20,20)))
for slot in range(260):
    stack,item=(1,24) if slot==0 else (0,0)  # wooden sword slot 0
    s.sendall(pkt(5,bytes([who])+struct.pack('<hh',slot,stack)+bytes([0])+struct.pack('<h',item)))
log('sent inventory (wooden sword slot0)')
s.sendall(pkt(50,bytes([who])+bytes(44)))
s.sendall(pkt(6)); log('sent RequestWorldInfo')
t,p=recv_until({7,2})
r=R(p); tm=r.i32(); bits=r.u8(); moon=r.u8(); maxx=r.i16(); maxy=r.i16(); sx=r.i16(); sy=r.i16()
log(f'WorldInfo time={tm} max={maxx}x{maxy} spawn={sx},{sy}')
s.sendall(pkt(8,struct.pack('<ii',sx,sy)))
end=time.time()+25; spawned=False
while time.time()<end:
    try: t,p=read_pkt(s,5)
    except Exception as e: log('read wait',e); break
    note(t,p)
    if t in (9,11) and not spawned:
        payload=bytes([who])+struct.pack('<hh',sx,sy)+struct.pack('<i',0)+bytes([1])+struct.pack('<hh',0,0)+bytes([0])
        s.sendall(pkt(12,payload)); log('sent SpawnPlayer'); spawned=True
log('spawned',spawned,'counts',dict(counts))
def controls(x,y,vx,vy,bits):
    # PlayerControls: four flag bytes, selected slot, then position and flagged velocity.
    pulley_flags = 0x14  # explicit velocity (bit 2), normal gravity (bit 4)
    payload=bytes([who,bits,pulley_flags,0,0,0])+struct.pack('<ffff',x,y,vx,vy)
    s.sendall(pkt(13,payload))
def chat(text):
    # NetModule 82, module 1 = chat; string + command byte (best-effort)
    try:
        s.sendall(pkt(82,struct.pack('<H',1)+enc_str(text)+bytes([0])))
        log('sent chat',text)
    except Exception as e: log('chat fail',e)
chat('seatbot v2 in, full night soak starting')
start=time.time(); last_chat=0; last_swing_log=0; swings=0; moves=0
while time.time()-start<DUR:
    el=time.time()-start
    # patrol: sine walk +-240px around spawn, direction bits left=4 right=8
    patrol=float(os.environ.get('SEATBOT_PATROL_PX','240'))
    ramp=float(os.environ.get('SEATBOT_DY_RAMP_SEC','0'))
    dy=float(os.environ.get('SEATBOT_DY_TILES','0'))*16.0*(min(1.0,el/ramp) if ramp else 1.0)
    phase=el/20.0; x=sx*16.0+math.sin(phase)*patrol; vx=math.cos(phase)*12.0 if patrol else 0.0
    bits=(8 if vx>0 else 4)
    if int(el)%7<2: bits|=32; swings+=1  # use-item swing windows
    if int(el)%13==0: bits|=16  # jump hop
    try: controls(x,sy*16.0+dy,vx,0.0,bits); moves+=1
    except Exception as e: log('controls fail',e); break
    if el-last_chat>120:
        chat(f'seatbot soak {int(el)}s, still here'); last_chat=el
    # drain packets briefly
    drain_deadline=time.monotonic()+0.25
    try:
        while time.monotonic()<drain_deadline:
            t,p=read_pkt(s,drain_deadline-time.monotonic()); note(t,p)
    except (TimeoutError, EOFError, OSError):
        pass
    time.sleep(0.75)
chat('seatbot v2 done, leaving')
log('TELEMETRY counts',dict(counts))
log('TELEMETRY worldtimes',times[:5],'...',times[-5:] if times else [])
log('TELEMETRY announces',announces)
log(f'TELEMETRY moves={moves} swingTicks~{swings} duration={DUR}')
s.close(); log('closed clean')
