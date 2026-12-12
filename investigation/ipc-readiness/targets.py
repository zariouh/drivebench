"""Only the concrete methods previously observed on the live IPC writer."""
import re

TARGET = re.compile(
    r"(?:MonoClock\.Ticks|Queue`1\[System\.UInt64\]\.Dequeue|"
    r"Dictionary`2\[System\.UInt64\|System\.UInt64\]\.(?:Remove|TryInsert))$"
)
