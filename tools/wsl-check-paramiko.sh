#!/usr/bin/env bash
python3 - <<'PY'
import paramiko
print(paramiko.__version__)
print(hasattr(paramiko, "InteractiveQuery"))
print(paramiko.InteractiveQuery)
PY
