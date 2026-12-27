"""Keep verification descendants scoped to their owner."""

import os
import signal
import subprocess
import sys
import time


def contain_windows_tree():
    """Join a private kill-on-close Job before launching any children."""
    if os.name != "nt":
        return
    import ctypes
    from ctypes import wintypes

    class BasicLimits(ctypes.Structure):
        _fields_ = [
            ("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64),
            ("flags", wintypes.DWORD), ("minimum", ctypes.c_size_t), ("maximum", ctypes.c_size_t),
            ("active", wintypes.DWORD), ("affinity", ctypes.c_size_t),
            ("priority", wintypes.DWORD), ("scheduling", wintypes.DWORD),
        ]

    class ExtendedLimits(ctypes.Structure):
        _fields_ = [("basic", BasicLimits), ("io_counters", ctypes.c_uint64 * 6),
                    ("memory_limits_and_peaks", ctypes.c_size_t * 4)]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = wintypes.HANDLE
    job = wintypes.HANDLE(kernel.CreateJobObjectW(None, None))
    limits = ExtendedLimits()
    limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    # The non-inheritable handle lives until process exit. Children inherit membership.
    if not job or not kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits)) \
            or not kernel.AssignProcessToJobObject(job, wintypes.HANDLE(-1)):
        raise ctypes.WinError(ctypes.get_last_error())


def launch_owned(command, **kwargs):
    if os.name == "nt":
        # Join the nested Job before spawning the tool, avoiding a race with fast grandchildren.
        return subprocess.Popen([sys.executable, __file__, *command],
                                creationflags=subprocess.CREATE_NEW_PROCESS_GROUP, **kwargs)
    return subprocess.Popen(command, start_new_session=True, **kwargs)


def wait_owned(process, timeout):
    if os.name != "nt":
        return process.wait(timeout=timeout)
    # A long WaitForSingleObject delays Python's console interrupt handler.
    deadline = None if timeout is None else time.monotonic() + timeout
    while process.poll() is None:
        if deadline is not None and time.monotonic() >= deadline:
            raise subprocess.TimeoutExpired(process.args, timeout)
        time.sleep(.1)
    return process.returncode


def stop_owned(process, graceful=False):
    if os.name == "nt":
        process.terminate()  # Closing the launcher's Job stops the entire tree.
        process.wait(timeout=10)
        return
    try:
        if process.poll() is None:
            if graceful:
                process.terminate()
            else:
                os.killpg(process.pid, signal.SIGTERM)
            process.wait(timeout=45 if graceful else 10)
    except (subprocess.TimeoutExpired, ProcessLookupError):
        pass
    # The leader can exit before descendants that ignored the graceful signal.
    try:
        os.killpg(process.pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    process.wait()


if __name__ == "__main__":
    contain_windows_tree()
    sys.exit(subprocess.call(sys.argv[1:]))
