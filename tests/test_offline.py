"""Run after the Windows build. Only uses generated demo audio."""
import sys
from pathlib import Path
from unittest.mock import patch

root = Path(__file__).resolve().parents[1]
data = (Path(sys.argv[1]).resolve() if len(sys.argv)>1 else root / 'dist') / 'ZoomCaption'
sys.path.insert(0, str(data))
import caption
import live
import cloud

events = []
caption.emit = lambda *row: events.append(row)
with patch('socket.socket.connect') as net, patch.object(cloud, 'api_key') as key:
    caption.main('test')
    net.assert_not_called()
    key.assert_not_called()
english = [e[1] for e in events if e[0] == 'FINAL']
chinese = [e[1] for e in events if e[0] == 'DONEZH' and e[3] == 'offline']
assert english and english == chinese
assert events[-1] == ('DONE',)
assert list(live.sentences("It costs 3.25. Please ask Dr. Smith.")) == ["It costs 3.25.", "Please ask Dr. Smith."]
with patch.object(caption, 'TARGET', 'TestApp.exe'), patch.object(caption.psutil, 'process_iter') as procs:
    from types import SimpleNamespace
    procs.return_value = [SimpleNamespace(pid=i, info={'pid': i, 'ppid': p, 'name': n})
                          for i, p, n in [(4, 2, 'testapp.exe'), (5, 4, 'TestApp.exe'), (6, 1, 'Other.exe')]]
    assert caption.application_pids() == {4}
print('Offline smoke test passed:', len(english), 'caption pairs')
