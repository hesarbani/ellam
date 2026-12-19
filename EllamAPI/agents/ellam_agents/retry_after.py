"""Normalize Retry-After to a bounded delay, never exposing the header."""
from email.utils import parsedate_to_datetime
from math import ceil
from time import time


def retry_seconds(value, now=None):
    if not isinstance(value, str) or len(value) > 128:
        return None
    value = value.strip()
    if value.isascii() and value.isdigit():
        delay = int(value)
    else:
        try:
            date = parsedate_to_datetime(value)
            if date.tzinfo is None:
                return None
            delay = ceil(date.timestamp() - (time() if now is None else now))
        except (ValueError, TypeError, OSError, OverflowError):
            return None
    return min(delay, 31_536_000) if delay > 0 else None
