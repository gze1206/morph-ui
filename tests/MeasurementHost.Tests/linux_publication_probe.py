"""Reproduce the Debian tmpfs fsync and renameat2 observations; not a durability test."""
import ctypes
import errno
import multiprocessing
import os
import tempfile


def move(source, target):
    libc = ctypes.CDLL(None, use_errno=True)
    result = libc.renameat2(-100, os.fsencode(source), -100, os.fsencode(target), 1)
    return result, ctypes.get_errno() if result else 0


def contender(source, target, start, ready, result):
    ready.put(True)
    start.wait()
    result.put(move(source, target))


def main():
    with tempfile.TemporaryDirectory(prefix="gh164-publish-") as root:
        source = os.path.join(root, "source")
        target = os.path.join(root, "target")
        with open(source, "wb") as stream:
            stream.write(b"source")
            stream.flush()
            os.fsync(stream.fileno())
        directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
        with open(target, "wb") as stream:
            stream.write(b"target")
        assert move(source, target) == (-1, errno.EEXIST)
        with open(source, "rb") as stream:
            assert stream.read() == b"source"
        with open(target, "rb") as stream:
            assert stream.read() == b"target"
        os.unlink(target)
        assert move(source, target) == (0, 0)
        with open(target, "rb") as stream:
            assert stream.read() == b"source"
        os.unlink(target)

        for iteration in range(100):
            sources = [os.path.join(root, f"{iteration}-{i}") for i in range(2)]
            for path in sources:
                with open(path, "wb") as stream:
                    stream.write(os.fsencode(os.path.basename(path)))
            start = multiprocessing.Event()
            ready = multiprocessing.Queue()
            result = multiprocessing.Queue()
            children = [multiprocessing.Process(target=contender, args=(path, target, start, ready, result)) for path in sources]
            started = []
            try:
                for child in children:
                    child.start()
                    started.append(child)
                for _ in children:
                    ready.get(timeout=30)
                start.set()
                outcomes = [result.get(timeout=30) for _ in children]
                for child in started:
                    child.join(timeout=30)
                    assert child.exitcode == 0
                assert sorted(outcomes) == [(-1, errno.EEXIST), (0, 0)]
                remaining = [path for path in sources if os.path.exists(path)]
                assert len(remaining) == 1
                with open(target, "rb") as stream:
                    assert stream.read() == os.fsencode(os.path.basename(next(path for path in sources if path not in remaining)))
                os.unlink(remaining[0])
                os.unlink(target)
            finally:
                for child in started:
                    if child.is_alive():
                        child.terminate()
                    child.join()
                ready.close()
                result.close()
        print("fsync=ok conflict=EEXIST absent=ok races=100 winners=1 losers=1")


if __name__ == "__main__":
    main()
