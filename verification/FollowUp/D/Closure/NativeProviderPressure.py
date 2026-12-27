"""Unmodified TCP flow control for actual live-provider file readers."""
import socket
import struct
import time
import uuid

import NativeProviders as providers

CONTROLS = ['NativeProviderPressure.py', *providers.CONTROLS]


def prepare(p, owner, source, session):
    providers.prepare(p, owner, source, session, '960x540')


def run(p):
    matrix = ProviderPressure(p)
    p.check('Native file provider attached', p.call('FollowUpB/LiveFixture', method='POST', body={'Action':'Attach'})['Attached'])
    try:
        p.check('Live bridge installed',p.call('FollowUpB/LiveGate',method='POST',body={})['Installed'])
        matrix.controls()
    finally:
        p.cleanup['ProviderDetached'] = p.call('FollowUpB/LiveFixture',method='DELETE')['Removed']


class ProviderPressure(providers.ProviderTests):
    def progress(self, trace):
        readers = self.p.call('FollowUpD/DerivedProgress')['Readers']
        matches = [r for r in readers if r['Trace']==trace and r.get('Position') is not None]
        return matches[-1] if matches else None

    def positive_controls(self, stage):
        self.exact(self.b)
        status,data,_,_ = self.p.request('Videos/'+self.item['public']+'/stream.mp4?Static=true',self.tokens['b'],
                                       headers={'Range':'bytes=1024-5119'})
        self.p.check('Public range remains exact during provider IO', status==206 and data==self.initial['a'][1024:5120],
                     Stage=stage,Status=status,Bytes=len(data),SHA256=self.p.digest(data))

    def reset(self, sock):
        sock.setsockopt(socket.SOL_SOCKET,socket.SO_LINGER,struct.pack('hh',1,0))
        sock.close()

    def stall(self, entry, stage):
        p = self.p
        trace = uuid.uuid4().hex
        sock = socket.socket(socket.AF_INET,socket.SOCK_STREAM)
        try:
            sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,4096)
            sock.settimeout(45)
            sock.connect(('127.0.0.1',p.a.port))
            request = ('GET /emby/'+entry['Path']+' HTTP/1.1\r\nHost: 127.0.0.1:'+str(p.a.port)
                       +'\r\nX-Emby-Token: '+self.tokens['a']+'\r\nX-D-Transfer-Trace: '+trace+'\r\nConnection: close\r\n\r\n')
            sock.sendall(request.encode('ascii'))
            data=bytearray()
            while b'\r\n\r\n' not in data:
                part=sock.recv(2048)
                assert part and len(data)<16384
                data.extend(part)
            header,prefix=data.split(b'\r\n\r\n',1)
            lines=header.decode('iso-8859-1').split('\r\n')
            fields={key.lower():val.strip() for key,val in (s.split(':',1) for s in lines[1:])}
            status=int(lines[0].split()[1])
            length=int(fields.get('content-length','0'))
            p.check('Live provider starts exact large response',status==200 and length==len(self.initial['a'])
                    and length>=8*1024*1024 and 'no-store' in fields.get('cache-control',''),
                    Stage=stage,Status=status,Length=length)
            while len(prefix)<128:
                part=sock.recv(128-len(prefix))
                assert part
                prefix.extend(part)
            assert prefix==self.initial['a'][:len(prefix)]
            previous = None
            stable = 0
            started=time.monotonic()
            while time.monotonic()-started < 45:
                point=self.progress(trace)
                if point and 0 < point['Position'] < length:
                    if previous==point['Position']: stable+=1
                    else: stable=0
                    previous=point['Position']
                    if stable>=3: break
                time.sleep(.25)
            p.check('Provider reader plateaus before EOF',stable>=3 and point['Length']==length
                    and point['BindingId']==point['LeaseId'] and point['Mode']=='Bytes'
                    and any(e['Identity']['JobItemId']==point['BindingId'] and e['State']=='Ready' for e in self.ledger()),
                    Stage=stage,Position=previous or 0,Length=length,SteadySamples=stable+1,ElapsedSeconds=time.monotonic()-started)
            self.positive_controls(stage)
            final=self.progress(trace)
            p.check('Provider reader remains stalled during B and public access',
                    final and final['Position']==previous,Stage=stage,Position=final['Position'] if final else None)
            return sock,prefix,previous+65536
        except BaseException:
            self.reset(sock)
            raise

    def drain(self, sock, received, bound, stage):
        sock.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,1024*1024)
        sock.settimeout(12)
        while True:
            try: data=sock.recv(65536)
            except ConnectionResetError: break
            if not data: break
            received.extend(data)
            assert len(received)<=bound, 'Unexpected reads after revocation'
        path=self.p.fixture/'received-transports'/('provider-'+stage+'.bin')
        path.parent.mkdir(exist_ok=True)
        assert not path.exists()
        path.write_bytes(received)
        expected=self.initial['a'][:len(received)]
        self.p.check('Stopped provider sends only the authorized buffered prefix',
                     received==expected and 128<=len(received)<=bound and len(received)<len(self.initial['a']),
                     Stage=stage,Bytes=len(received),Bound=bound,Length=len(self.initial['a']),
                     SHA256=self.p.digest(received),ExpectedSHA256=self.p.digest(expected),
                     Artifact=path.relative_to(self.p.fixture).as_posix())

    def controls(self):
        p=self.p
        install=p.call('FollowUpD/DerivedProgress',method='POST',body={'ItemId':int(self.item['a'])})
        p.check('Provider progress observer installed',install['Installed'])
        self.b=self.open('b')
        entry=self.open('a')
        self.exact(entry)
        for stage in ('reset-one','reset-two','close','delete'):
            if stage=='delete': entry=self.open('a')
            self.refused('Foreign live read denied while provider active',entry['Path'],'b',Stage=stage)
            sock,prefix,bound=self.stall(entry,stage)
            try:
                started=time.monotonic()
                if stage.startswith('reset'):
                    self.reset(sock)
                    self.info(entry)
                    status,data,_,_=p.request(entry['Path'],self.tokens['a'],headers={'Range':'bytes=8192-16383'})
                    p.check('Provider survives TCP reset with exact retry',status==206 and data==self.initial['a'][8192:16384],
                            Stage=stage,Bytes=len(data),Status=status,SHA256=p.digest(data),ElapsedSeconds=time.monotonic()-started)
                    continue
                if stage=='close':
                    self.close(entry)
                else:
                    profile=p.call('YouTubePlugin/MyProfile',self.tokens['a'])
                    result=p.call('YouTubePlugin/MyProfile/Delete',self.tokens['a'],'POST',dict(ExpectedRevision=profile['Revision']))
                    assert result['State']=='Deleted'
                elapsed=time.monotonic()-started
                p.check('Mutation returns while provider is stalled', elapsed<5, Stage=stage, ElapsedSeconds=elapsed)
                self.drain(sock,prefix,bound,stage)
                self.after(entry,stage)
                self.positive_controls('after-'+stage)
            finally:
                sock.close()
        self.close(self.b)
        self.public_control()
        deadline=time.monotonic()+15
        while True:
            state=p.call('FollowUpB/LiveGate')
            rows=self.ledger()
            if state['ActiveConsumers']==0 and all(x['State']=='Purged' for x in rows): break
            if time.monotonic()>deadline:break
            time.sleep(.1)
        p.check('All pressured provider leases purged',state['ActiveConsumers']==0 and len(rows)==3 and all(
            x['State']=='Purged' for x in rows),ActiveConsumers=state['ActiveConsumers'],Purged=len(rows))
        summary=p.call('FollowUpB/LiveFixture')
        for item,count in [('a',2),('b',1)]:
            opens=summary['ProviderOpenCalls'].get(self.item[item],0)
            closes=summary['ProviderCloseCalls'].get(self.item[item],0)
            p.check('Each pressured provider closes once',opens==closes==count,Item=item,Opens=opens,Closes=closes)
