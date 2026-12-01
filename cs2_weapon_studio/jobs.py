"""Worker threads for the heavy parts (texture compression, the glove baker). They never touch Blender's data."""

import os
from concurrent.futures import ThreadPoolExecutor

WORKERS = min(8, max(1, (os.cpu_count() or 2) - 1))
_POOL = None


def pool():
    global _POOL
    if _POOL is None:
        _POOL = ThreadPoolExecutor(WORKERS, thread_name_prefix="cs2studio")
    return _POOL


def shutdown():
    global _POOL
    if _POOL is not None:
        _POOL.shutdown(wait=False, cancel_futures=True)
        _POOL = None
