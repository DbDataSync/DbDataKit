# CTRHOST-13: the relay carries connections opened from either end

## Built so far

- Nothing yet; reading the relay library, the launcher's use of it and the spike's host channel.

## Plan

- `RelayChannel` takes which end it is (the end that starts the relay, or the relay); each end numbers the connections it opens (odd, even), and each
  end with a target takes the other's opens.
- `ContainerRelay` and the relay program take an optional second socket: connections the starter opens are connected to it.
- The launcher's wslc side and the spike's probe follow the new constructor.

## Open questions

## Defaults taken
