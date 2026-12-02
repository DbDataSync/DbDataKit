# CLOUDDEV-4: the preview

## Built

- `scripts/dev-instance.sh start` prints `dev-instance: preview: port 7800 (the console, https://localhost:7800)` each time it starts the console.
- `DBDATAKIT_DEV_PUBLIC_URL` is passed to the console as `--public-url`; a running console started with another value is named with the restart.
- Tests in `scripts/tests/test_dev_instance.py`.

## Not built / to check

- The by-hand check in the Claude app's preview.

## Defaults

- The preview's address is not known to the script; the session sets `DBDATAKIT_DEV_PUBLIC_URL`.
