"""English / Simplified Chinese local caption worker. Only stdout communicates with the GUI."""
import os, sys, time, wave, re, threading, subprocess, warnings
from pathlib import Path
BASE=Path(__file__).resolve().parent
sys.path.insert(0,str(BASE/'lib'))
sys.path.insert(1,str(Path(__file__).resolve().parent))
os.chdir(BASE)
os.environ['OPENBLAS_NUM_THREADS']='1'
os.environ['OMP_WAIT_POLICY']='PASSIVE'
warnings.filterwarnings("ignore",message="pkg_resources is deprecated.*")
emit_lock=threading.Lock()
def emit(*args):
    with emit_lock:print('\t'.join(str(s).replace('\n',' ').replace('\t',' ').strip() for s in args), flush=True)

def devices():
    import pyaudiowpatch as pa
    with pa.PyAudio() as audio:
        for d in audio.get_loopback_device_info_generator():
            if d['isLoopbackDevice']:
                emit('DEVICE',d['index'],d['name'].replace(' [Loopback]',''))

if __name__=='__main__' and sys.argv[1:]==['devices']:
    devices()
    sys.exit()

import numpy as np
import ctranslate2 as ct
import sentencepiece as sp
import sherpa_onnx, psutil, soxr
from collections import deque

class Engine:
    def __init__(self,model=None):
        from cloud import Translator
        self.model=model
        self.seq=1
        p=Path('models/sherpa-onnx-online-punct-en-2024-08-06')
        self.punctuation=sherpa_onnx.OnlinePunctuation(sherpa_onnx.OnlinePunctuationConfig(
            sherpa_onnx.OnlinePunctuationModelConfig(str(p/'model.int8.onnx'),str(p/'bpe.vocab'))))
        m=Path('models/translate-en_zh-1_9')
        a=Path('models/sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-480ms-int8')
        self.sp=sp.SentencePieceProcessor(model_file=str(m/'sentencepiece.model'))
        self.ct=ct.Translator(str(m/'model'),device='cpu',compute_type='int8',intra_threads=3,inter_threads=1)
        self.asr=sherpa_onnx.OnlineRecognizer.from_transducer(
            tokens=str(a/'tokens.txt'),encoder=str(a/'encoder.int8.onnx'),
            decoder=str(a/'decoder.int8.onnx'),joiner=str(a/'joiner.int8.onnx'),
            num_threads=2,enable_endpoint_detection=False)
        self.translator=Translator(emit,self.translate,model)
        self.reset()
    def reset(self):
        self.stream=self.asr.create_stream()
        self.lead=np.zeros(8960,dtype='float32')
        self.last=''
        self.quiet=0
        self.total=0
        self.preview=''
        self.candidate=None
        self.changed_at=0
        self.startword=0
        self.wordtimes=[]
        self.current=''
        self.idle=True
    def translate(self,txt):
        # Very short expressions are ambiguous for OPUS-MT. Use a short meeting glossary.
        common={'good morning':'早上好','good morning everyone':'大家早上好','good afternoon':'下午好',
                'good afternoon everyone':'大家下午好','good evening':'晚上好','good evening everyone':'大家晚上好',
                'hello everyone':'大家好','hello':'你好','hi':'你好','hi everyone':'大家好','thanks':'谢谢',
                'thank you':'谢谢','thank you everyone':'谢谢大家','thank you very much':'非常感谢',
                'you are welcome':'不客气',"you're welcome":'不客气','yes':'是的','no':'不','ok':'好的',
                'okay':'好的','right':'好的','all right':'好的','sorry':'抱歉','goodbye':'再见'}
        key=txt.lower().rstrip('?.!').replace(',','')
        if key in common: return common[key]+'。'
        tokens=self.sp.encode_as_pieces(txt)
        result=self.ct.translate_batch([tokens],beam_size=3,max_decoding_length=min(720,len(tokens)*3+20),no_repeat_ngram_size=5)[0]
        zh=''.join(result.hypotheses[0]).replace('▁',' ').strip()
        zh=re.sub(r'(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])','',zh)
        zh=re.sub(r',\s*(?![0-9])','，',zh)
        zh=re.sub(r'\.$','。',zh)
        return zh.replace('?', '？').replace('!', '！').strip()
    def format(self,raw):
        raw=re.sub(r"\bto day\b","today",raw)
        raw=re.sub(r"\bevery one\b","everyone",raw)
        text=re.sub(r"\bi\b","I",raw)
        text=re.sub(r'\b(zoom|monday|tuesday|wednesday|thursday|friday|saturday|sunday|english|chinese)\b',
                    lambda m:m[0].title(),text)
        text=re.sub(r'\b(ai|api|cpu|gpu|pdf|usb|sql|html)\b',lambda m:m[0].upper(),text)
        return text[0].upper()+text[1:]
    def punctuate(self,raw):
        if not raw:return ''
        text=self.punctuation.add_punctuation_with_case(raw.lower()).strip()
        # Use inferred case and punctuation only if they preserve every spoken word.
        if re.sub(r'[^\w]','',text.lower())!=re.sub(r'[^\w]','',raw.lower()) or len(text.split())!=len(raw.split()):
            text=raw
        return text[0].upper()+text[1:]
    def commit(self,raw):
        if not raw.strip():return
        en=self.format(raw.strip().rstrip(' ,:;'))
        en=re.sub(r'\bdead line\b','deadline',en,flags=re.I)
        en=re.sub(r'\bper cent\b','percent',en,flags=re.I)
        en=re.sub(r'\bnew model\b','new model',en,flags=re.I) if ' new model' in en.lower() else en
        if re.search(r"(?:^|, )(?:do|did|does|can|would|will|could|have|are|is|should) (?:you|we|i|he|she|it|anyone|everyone|there|the team)\b",en,re.I):
            en=en.rstrip('.?!')+'?'
        elif en[-1] not in '?!.' : en+='.'
        emit('FINAL',self.seq,en)
        self.translator.submit(self.seq,en)
        self.seq+=1
        self.preview=''
        self.current=''
        self.candidate=None
    def unfinished(self,words):
        if not words:return False
        if words[-1].lower() in self.open_tail:return True
        if words[0].lower() in self.dependent and len(words)<=12:
            formatted=self.punctuate(' '.join(words))
            if not re.search(r'[,;]\s+\S+\s+\S+',formatted):return True
        return False
    open_tail=set("a an the and or but because although unless than while with of by if for until after before as when whether whose that which this how on in at from to between without so under into about through our their my your its his her i you we he it they she i'm we're you'll would could should will shall can may must has have had should be been is are was were do does did not want need going think".split())
    dependent=set("if when before after because unless although while whether until once whenever since despite".split())
    continuation=set("which that whose where whom because unless than including with of for by to from during through into without before until instead".split())
    def boundaries(self,raw):
        """Punctuation supported by right context. No character-count or line-length cuts."""
        words=raw.split()
        if self.startword>=len(words):return
        while self.startword<len(words):
            tail=words[self.startword:]
            punct=self.punctuate(' '.join(tail))
            shown=punct.split()
            # Weak punctuation predictions between tightly connected words must
            # not outweigh a stronger clause boundary with a genuine pause.
            for j in range(1,len(shown)):
                n=self.startword+j
                if shown[j-1].endswith(('.','?','!')) and n<len(self.wordtimes):
                    distance=self.wordtimes[n][0]-self.wordtimes[n-1][1]
                    if distance<.48 and tail[j].lower() not in ('i','we','can','do','how','why','what','please','they','it','this','he','she','thank'):
                        shown[j-1]=shown[j-1].rstrip('.!?')
                        if tail[j].lower() not in ('monday','tuesday','wednesday','thursday','friday','saturday','sunday'):
                            shown[j]=tail[j]
            punct=' '.join(shown)
            found=0
            for i in range(1,len(tail)):
                n=self.startword+i
                gap=(self.wordtimes[n][0]-self.wordtimes[n-1][1] if n<len(self.wordtimes) else 0.)
                left=tail[:i]
                right=tail[i].lower()
                stop=shown[i-1].endswith(('.','?','!'))
                # A brief gap after a subject or an introductory clause is not an endpoint.
                if not stop and gap<.87:continue
                if self.unfinished(left) and gap<2.1:continue
                if right in self.continuation and gap<1.7:continue
                if i<3 and gap<1.2 and ' '.join(left) not in ('yes','no','thanks','thank you','all right','okay','ok','good morning'):continue
                if gap>=1.55 or (stop and (gap>=0.63 or len(tail)-i>=3)) or (gap>=.87 and i>=5 and right in ('i','we','it','the','this','please','can','could','what','do','let',"let's",'now','thank','our','you','how')):
                    if gap<1.03 and self.candidate!=n and len(tail)-i<5:
                        self.candidate=n
                        break
                    found=i
                    break
            if found:
                self.commit(' '.join(shown[:found]))
                self.startword+=found
            else:
                self.current=punct
                display=self.format(punct.rstrip('.,?!:; '))
                if self.preview!=display and display:
                    self.preview=display
                    emit('DRAFT',self.seq,display)
                break
    def update(self):
        r=self.asr
        txt=r.get_result(self.stream).strip()
        if not txt or txt==self.last:return
        self.changed_at=self.total
        self.last=txt
        times=r.timestamps(self.stream)
        tokens=r.tokens(self.stream)
        mapping=[]
        for token,t in zip(tokens,times):
            if not token.strip():continue
            if token[0].isspace() or not mapping:mapping.append([t,t])
            else:mapping[-1][1]=t
        self.wordtimes=mapping if len(mapping)==len(txt.split()) else []
        self.boundaries(txt)
    def finalize(self):
        if self.current:
            self.commit(self.current)
            self.startword=len(self.last.split())
    def feed(self,data):
        peak=float(np.max(np.abs(data))) if data.size else 0.
        if peak>0.001:
            self.quiet=0
            if self.idle:self.stream.accept_waveform(16000,self.lead)
            self.idle=False
        else:
            self.quiet+=len(data)
            if self.idle:
                self.lead=np.concatenate((self.lead,data))[-8960:]
                return
        self.total+=len(data)
        self.stream.accept_waveform(16000,data)
        while self.asr.is_ready(self.stream):
            self.asr.decode_stream(self.stream)
            self.update()
        if self.current:
            silent=self.quiet/16000
            stable=(self.total-self.changed_at)/16000
            if (silent>=1.12 and stable>=.48) or stable>=1.9:
                tail=self.last.split()[self.startword:]
                if silent>=2.55 or stable>=3.1 or not self.unfinished(tail):
                    self.finalize()
        if self.quiet>=48000 or (self.total>16000*95 and not self.current and self.quiet>=21500):
            self.finalize()
            self.reset()
    def finish(self):
        if not self.idle:
            for _ in range(28):self.feed(np.zeros(800,dtype='float32'))
        self.finalize()
        self.translator.done.wait(24)

# The mode names stay compatible with earlier versions of the desktop UI.
TARGET = os.environ.get('ZC_TARGET_PROCESS', 'Zoom.exe')
APP_NAME = TARGET[:-4] if TARGET.lower().endswith('.exe') else TARGET

def application_pids():
    procs={}
    for p in psutil.process_iter(['pid','name','ppid']):
        if (p.info['name'] or '').casefold()==TARGET.casefold():
            procs[p.pid]=p.info['ppid']
    return {pid for pid,parent in procs.items() if parent not in procs}

class ApplicationPipe:
    def __init__(self,pid):
        self.audio=deque(maxlen=60)
        self.proc=subprocess.Popen([str(BASE/'ZoomAudio.exe'),str(pid),str(os.getpid())],
                      stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
                      creationflags=subprocess.CREATE_NO_WINDOW)
        self.ready=False
        threading.Thread(target=self.pump,daemon=True).start()
    def pump(self):
        with self.proc.stdout as pipe:
            if pipe.read(1)!=b'\x01':return
            self.ready=True
            while True:
                x=pipe.read(9600)
                if len(x)!=9600:break
                self.audio.append(np.frombuffer(x,'<i2').reshape(-1,2).mean(axis=1,dtype=np.float32)/32768.)
    def stop(self):
        if self.proc.poll() is None:self.proc.terminate()

def application_blocks(mixed=False):
    pipes={}
    nextcheck=0
    state=''
    failures=0
    try:
        while True:
            if time.monotonic()>=nextcheck:
                nextcheck=time.monotonic()+1.
                ids=application_pids()
                for pid in list(pipes):
                    if pid not in ids or pipes[pid].proc.poll() is not None:
                        if pid in ids: failures+=1
                        pipes.pop(pid).stop()
                if failures>=3 and not pipes:raise RuntimeError('loopback')
                for pid in ids-pipes.keys():pipes[pid]=ApplicationPipe(pid)
            ready=[p for p in pipes.values() if p.ready]
            new=(APP_NAME+' 和麦克风 · 等待声音' if mixed else '仅 '+APP_NAME+' · 等待声音') if ready else ('正在连接 '+APP_NAME if pipes else '等待打开 '+APP_NAME)
            if new!=state:
                if not mixed:emit('STATE',new)
                state=new
                yield new if mixed else None
            parts=[p.audio.popleft() for p in ready if p.audio]
            if not parts:
                time.sleep(0.008 if pipes else 0.25)
                continue
            if len(parts)==1: x=parts[0]
            else:x=np.clip(sum(parts),-1.,1.)
            yield x

    finally:
        for pipe in pipes.values():pipe.stop()


class MicProblem(Exception):
    pass

def mic_stream(audio,pa):
    try:
        host=audio.get_host_api_info_by_type(pa.paWASAPI)
        index=int(host['defaultInputDevice'])
        if index<0:raise MicProblem()
        d=audio.get_device_info_by_index(index)
        if d.get('isLoopbackDevice') or not d['maxInputChannels'] or d['hostApi']!=host['index']:
            raise MicProblem()
        channels=min(2,int(d['maxInputChannels']))
        rate=int(d['defaultSampleRate'])
        chunk=rate//20
        if not audio.is_format_supported(rate,input_device=index,input_channels=channels,input_format=pa.paInt16):
            channels=int(d['maxInputChannels'])
        stream=audio.open(format=pa.paInt16,channels=channels,rate=rate,input=True,input_device_index=index,
                          frames_per_buffer=chunk)
        return stream,channels,rate,chunk
    except Exception as e:raise MicProblem() from e

def mic_input():
    import pyaudiowpatch as pa
    with pa.PyAudio() as audio:
        stream,ch,rate,n=mic_stream(audio,pa)
        try:
            while True:
                try:raw=stream.read(n,exception_on_overflow=False)
                except Exception as e:raise MicProblem() from e
                yield np.frombuffer(raw,'<i2').reshape(-1,ch).mean(axis=1,dtype=np.float32)/32768.,rate
        finally:
            stream.close()

def mix_audio(mic,zoom):
    if zoom is None:return mic
    if zoom.size!=mic.size:
        zoom=soxr.resample(zoom,zoom.size,mic.size,quality='LQ')
        zoom=np.pad(zoom,(0,max(0,mic.size-zoom.size)))[:mic.size]
    return np.clip(mic+zoom,-1.,1.)

def microphone_blocks(mixed):
    if not mixed:
        emit('STATE','麦克风 · 等待声音')
        yield from mic_input()
        return
    # Use the microphone's audio clock. The application has its own render clock and may be silent.
    # The microphone is open only while the application audio pipe is ready.
    import queue
    events=queue.SimpleQueue()
    audio=deque(maxlen=24)
    def receive():
        try:
            for z in application_blocks(True):
                if isinstance(z,str):
                    audio.clear()
                    events.put(z)
                else:audio.append(z)
        except Exception:
            events.put('FAILED')
    threading.Thread(target=receive,daemon=True).start()
    mic=None
    try:
        while True:
            if mic is None or not events.empty():
                state=events.get()
                if mic is not None:mic.close()
                mic=None
                if state=='FAILED':raise RuntimeError('zoom')
                emit('STATE',state)
                yield None,48000
                if '等待声音' in state:mic=mic_input()
                continue
            block,rate=next(mic)
            try:z=audio.popleft()
            except IndexError:z=None
            yield mix_audio(block,z),rate
    finally:
        if mic is not None:mic.close()

def playback_blocks(source):
    import pyaudiowpatch as pa
    with pa.PyAudio() as audio:
        d=audio.get_default_wasapi_loopback() if source=='default' else audio.get_device_info_by_index(int(source))
        if not d.get('isLoopbackDevice'):raise ValueError('Not a render device')
        channels=int(d['maxInputChannels'])
        rate=int(d['defaultSampleRate'])
        chunk=rate//20
        stream=audio.open(format=pa.paInt16,channels=channels,rate=rate,input=True,
                          input_device_index=d['index'],frames_per_buffer=chunk)
        try:
            emit('STATE','播放设备 · 等待声音')
            while True:
                v=stream.read(chunk,exception_on_overflow=False)
                yield np.frombuffer(v,'<i2').reshape(-1,channels).mean(axis=1,dtype=np.float32)/32768.,rate
        finally:
            stream.close()

def demo_blocks(realtime):
    emit('STATE','试播中 · 合成英语')
    with wave.open('demo.wav') as f:
        x=np.frombuffer(f.readframes(f.getnframes()),'<i2').astype('float32')/32768.
    x=np.pad(x,(0,38000))
    start=time.monotonic()
    for offset in range(0,len(x),800):
        if realtime: time.sleep(max(0,start+offset/16000-time.monotonic()))
        yield x[offset:offset+800],16000

def main(source,model=None,speech=False,context=True):
    if source in ('zoom','mix') and not application_pids():
        emit('STATE','等待打开 '+APP_NAME)
        while not application_pids():time.sleep(0.8)
    emit('STATE','正在加载语音识别')
    engine=Engine(model)
    engine.translator.use_context=context
    rate_out=16000
    if speech:
        from cloud import MODELS
        if model not in MODELS:raise ValueError('missing translation model')
        try:
            from live import LiveEngine
            engine=LiveEngine(engine,emit)
            rate_out=24000
        except Exception:
            emit('ASR','local')
    if source in ('demo','test'):
        blocks=demo_blocks(source=='demo')
    elif source in ('mic','mix'):
        blocks=microphone_blocks(source=='mix')
    elif source=='zoom':
        blocks=((x,48000) for x in application_blocks())
    else:
        blocks=playback_blocks(source)
    resampler=None
    last_meter=0.
    for x,rate in blocks:
        if x is None:
            if rate_out==24000:engine.boundary()
            else:
                engine.finalize()
                engine.reset()
            resampler=None
            continue
        if rate!=rate_out:
            if resampler is None:resampler=soxr.ResampleStream(rate,rate_out,1,dtype='float32',quality='HQ')
            x=resampler.resample_chunk(x)
        if not x.size:continue
        now=time.monotonic()
        if now-last_meter>0.15:
            emit('LEVEL',min(100,round(float(np.max(np.abs(x)))**0.5*150)))
            last_meter=now
        engine.feed(x)
    engine.finish()
    emit('DONE')

if __name__=='__main__':
    try:main(sys.argv[1],sys.argv[2] if len(sys.argv)>2 else None,
             '--speech' in sys.argv[3:], '--no-context' not in sys.argv[3:])
    except Exception as exc:
        emit('FAIL',type(exc).__name__)
        if sys.argv[1]=='test':raise
        sys.exit(1)
