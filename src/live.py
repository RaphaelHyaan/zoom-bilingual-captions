"""Live English transcription through the application's configured TLS connection."""
import base64
import json
import time
import threading
import queue
import re

import numpy as np
import soxr
import sherpa_onnx

import websocket
import cloud

URL = 'wss://api.openai.com/v1/realtime?intent=transcription'


def configuration():
    # No prompt, vocabulary, transcript, or translation context is sent to ASR.
    return {'type': 'session.update', 'session': {
        'type': 'transcription', 'audio': {'input': {
            'format': {'type': 'audio/pcm', 'rate': 24000},
            'transcription': {'model': 'gpt-live-transcribe',
                              'languages': ['en'], 'delay': 'medium'},
            'turn_detection': None}}}}


def connect():
    tunnel = cloud.Client(timeout=9)
    tunnel.connect()
    sock = tunnel.conn.sock
    tunnel.conn.sock = None
    try:
        ws = websocket.create_connection(
            URL, socket=sock, header={'Authorization': 'Bearer ' + cloud.api_key()},
            timeout=10, redirect_limit=0, enable_multithread=True)
        if ws.getstatus() != 101:
            raise ConnectionError()
        ws.send(json.dumps(configuration()))
        return ws
    except BaseException:
        sock.close()
        raise


def send(ws, pcm):
    if pcm:
        ws.send(json.dumps({'type': 'input_audio_buffer.append',
                            'audio': base64.b64encode(pcm).decode('ascii')}))
    else:
        ws.send('{"type":"input_audio_buffer.commit"}')


class Channel:
    """One in-flight commit at a time. Capture continues independently."""
    def __init__(self):
        self.ws = connect()
        self.events = queue.Queue()
        self.text = ''
        self.item = None
        self.started = self.ping = time.monotonic()
        threading.Thread(target=self._read, daemon=True).start()
        try:
            deadline = time.monotonic() + 8
            while self.event(deadline)['type'] != 'session.updated':
                pass
        except Exception:
            self.close()
            raise

    def _read(self):
        try:
            while True:
                self.events.put(json.loads(self.ws.recv()))
        except Exception:
            self.events.put(None)

    def event(self, deadline):
        e = self.events.get(timeout=max(0., deadline - time.monotonic()))
        if not e or e['type'] == 'error' or e['type'].endswith('.failed'):
            raise ConnectionError()
        return e

    def read(self, draft, committed=False):
        deadline = time.monotonic() + 7
        while committed or not self.events.empty():
            e = self.event(deadline)
            kind = e['type']
            if not (kind == 'input_audio_buffer.committed' or
                    kind.startswith('conversation.item.input_audio_transcription.')):
                continue
            if not self.item:
                self.item = e['item_id']
            if self.item != e['item_id']:
                raise ValueError('Unexpected transcription order')
            if kind.endswith('.delta'):
                self.text += e.get('delta') or ''
                draft(self.text)
            elif kind.endswith('.completed'):
                if not committed:
                    raise ValueError('Unexpected end of turn')
                self.item, self.text = None, ''
                return ' '.join((e.get('transcript') or '').split())
        if time.monotonic() - self.ping >= 5:
            self.ws.ping()
            self.ping = time.monotonic()

    def close(self):
        try:
            self.ws.abort()
        except Exception:
            pass
        self.ws.shutdown()


def sentences(text):
    """Split only a finished transcript, preserving common abbreviations and decimals."""
    start = 0
    for match in re.finditer(r"""[.!?]["”']?\s+(?=[A-Z0-9"“])""", text):
        left = text[start:match.end()].strip()
        if re.search(r'\b(?:(?:[A-Za-z]\.)+|Mr\.|Ms\.|Mrs\.|Dr\.|Prof\.|Sr\.|Jr\.|St\.|No\.|Inc\.|vs\.)$', left, re.I):
            continue
        if left:
            yield left
        start = match.end()
    if text[start:].strip():
        yield text[start:].strip()


def make_vad():
    config = sherpa_onnx.VadModelConfig()
    config.silero_vad.model = 'models/silero_vad_v5.onnx'
    config.silero_vad.min_silence_duration = .16
    config.silero_vad.min_speech_duration = .13
    config.silero_vad.threshold = .41
    config.silero_vad.max_speech_duration = 60.
    config.sample_rate = 16000
    return sherpa_onnx.VoiceActivityDetector(config, buffer_size_in_seconds=70)


RATE = 24000
END, RESET = object(), object()


class LiveEngine:
    """24 kHz capture, local voice detection, incremental English and final-only MT."""
    def __init__(self, local, emit):
        self.local = local
        self.emit = emit
        self.vad = make_vad()
        self.q = queue.Queue(maxsize=600)
        self.net = None
        self.offline = False
        self.failed = None
        self.reset()
        self.worker = threading.Thread(target=self.run, daemon=True)
        self.worker.start()

    def reset(self):
        self.vad.reset()
        self.down = soxr.ResampleStream(RATE, 16000, 1, dtype='float32', quality='HQ')
        self.buffer = np.empty(0, 'float32')
        self.lead = np.empty(0, 'float32')
        self.clear()

    def clear(self):
        self.audio = bytearray()
        self.sent = self.quiet = 0
        self.preview = ''
        self.released = []
        self.before = []


    def publish(self, line):
        seq = self.local.seq
        self.emit('FINAL', seq, line)
        self.local.translator.submit(seq, line)
        self.local.seq += 1

    def rollback(self):
        if self.released:
            self.emit('ROLLBACK', self.local.seq - len(self.released))
            self.local.seq += 1  # Ignore any late translations for retired row IDs.
            self.local.translator.context = self.before
            self.released = []
        elif self.preview:
            self.emit('DISCARD', self.local.seq)
        self.preview = ''

    def remaining(self, value):
        if self.released:
            prefix = ' '.join(self.released)
            if value == prefix or value.startswith(prefix + ' '):
                return value[len(prefix):].strip()
            self.rollback()
        return value

    def draft(self, text):
        value = ' '.join(text.split())
        if not value or value == self.preview:
            return
        # Release whole sentences during extended uninterrupted speech, not
        # every partial. Reconcile against the authoritative turn on completion.
        next_text = self.remaining(value)
        self.preview = value
        parts = list(sentences(next_text))
        while len(parts) > 1:
            words = parts[0].rstrip('.!?').lower().split()
            rest = ' '.join(parts[1:])
            if not words or words[-1] in self.local.open_tail or len(rest.split()) < 3:
                break
            if len(words) < 3 and not parts[0].endswith(('?', '!')):
                break
            if not self.released:
                self.before = list(self.local.translator.context)
            line = parts.pop(0)
            self.publish(line)
            self.released.append(line)
        if parts:
            self.emit('DRAFT', self.local.seq, ' '.join(parts))

    def close(self):
        if self.net:
            self.net.close()
            self.net = None

    def commit(self):
        if not self.audio:
            return
        if self.sent < len(self.audio):
            send(self.net.ws, self.audio[self.sent:])
        send(self.net.ws, None)
        value = self.net.read(self.draft, committed=True)
        value = self.remaining(value)
        if not value and self.preview:
            self.emit('DISCARD', self.local.seq)
        for line in sentences(value):
            self.publish(line)
        self.clear()

    def fallback(self):
        # Never upload a failed turn again. Replay its unconfirmed audio locally.
        self.offline = True
        self.close()
        self.emit('ASR', 'local')
        self.rollback()
        if self.audio or self.lead.size:
            signal = np.concatenate((np.frombuffer(self.audio, '<i2').astype('float32') / 32768., self.lead))
            pcm = soxr.resample(signal, RATE, 16000)
            for i in range(0, len(pcm), 800):
                self.local.feed(pcm[i:i+800])
        self.clear()

    def poll(self):
        if not self.net:
            return
        try:
            self.net.read(self.draft)
            if not self.audio and time.monotonic() - self.net.started > 2700:
                self.close()
        except Exception:
            if self.audio:
                self.fallback()
            else:
                self.close()

    def append(self, x):
        if self.offline:
            samples = self.down.resample_chunk(x)
            if samples.size:
                self.local.feed(samples)
            return
        small = self.down.resample_chunk(x)
        self.buffer = np.concatenate((self.buffer, small))
        while self.buffer.size >= 512:
            self.vad.accept_waveform(self.buffer[:512])
            self.buffer = self.buffer[512:]
            while not self.vad.empty():
                self.vad.pop()
        voice = self.vad.is_speech_detected()
        if not self.audio:
            self.lead = np.concatenate((self.lead, x))[-int(.56 * RATE):]
            if not voice:
                return
            x, self.lead = self.lead, np.empty(0, 'float32')
        self.audio.extend(np.clip(x * 32768., -32768, 32767).astype('<i2').tobytes())
        self.quiet = 0 if voice else self.quiet + len(x)
        if not self.net:
            self.net = Channel()
        # The VAD confirms a new onset late. Withhold the tail of a gap so the
        # next speaker's first word cannot be attached to the preceding turn.
        hold = min(self.quiet, int(.40 * RATE)) * 2
        ready = len(self.audio) - hold
        if ready - self.sent >= int(.08 * RATE * 2):
            send(self.net.ws, self.audio[self.sent:ready])
            self.sent = ready
        # Give short hesitations and unfinished clauses more room. A visual wrap
        # has no effect on buffer commits. Guard against unbounded continuous speech.
        elapsed = len(self.audio) / (2 * RATE)
        text = self.preview.rstrip()
        words = text.lower().rstrip('.,?!;:"”').split()
        closed = text.endswith(('.', '?', '!')) and words and words[-1] not in self.local.open_tail
        pause = .68 if closed else 1.55
        if len(words) < 4 and not text.endswith('?'):
            pause = max(pause, 1.25)
        if self.quiet >= pause * RATE or (elapsed > 24 and self.quiet >= .35 * RATE) or elapsed >= 46:
            if hold:
                self.lead = np.frombuffer(self.audio[-hold:], '<i2').astype('float32') / 32768.
                del self.audio[-hold:]
            self.commit()

    def run(self):
        try:
            try:
                self.net = Channel()
                self.emit('ASR', 'live')
            except Exception:
                self.fallback()
            while True:
                self.poll()
                try:
                    x = self.q.get(timeout=.08)
                except queue.Empty:
                    # Some loopback devices stop producing frames during silence.
                    if self.audio and time.monotonic() - self.received > 1.8:
                        try:
                            self.commit()
                        except Exception:
                            self.fallback()
                    continue
                if x is END or x is RESET:
                    if self.audio:
                        try:
                            self.commit()
                        except Exception:
                            self.fallback()
                    if x is END:
                        break
                    if self.offline:
                        self.local.finalize()
                        self.local.reset()
                    self.reset()
                    continue
                self.received = time.monotonic()
                if self.offline:
                    self.append(x)
                else:
                    try:
                        self.append(x)
                    except Exception:
                        self.fallback()
            self.local.finish()
        except Exception as exc:
            self.failed = type(exc).__name__
        finally:
            self.close()

    def feed(self, x):
        if self.failed:
            raise RuntimeError(self.failed)
        self.q.put(x, timeout=5)

    def boundary(self):
        self.feed(RESET)

    def finish(self):
        self.feed(END)
        self.worker.join(65)
        self.down = None
        if self.failed or self.worker.is_alive():
            raise RuntimeError('Transcription stopped')
