#!/usr/bin/env bash
set -euo pipefail

# Renders the main pages once on a new web slot before it takes traffic, so the first members
# after a deploy don't wait for its first-request work (about 1.2 s for the home page in
# production). Requests look like Nginx's: HTTPS forwarded for veganadda.com, signed out.
# A failure is only a warning: readiness has already passed and the slot can serve.
binding="${1:?Supply the loopback address and port, for example 127.0.0.1:5080}"
[[ "$binding" =~ ^127\.0\.0\.1:([0-9]{1,5})$ ]] || { echo 'Warm-up must use a 127.0.0.1 binding' >&2; exit 1; }

for path in / /forum /events; do
  status=$(curl --silent --output /dev/null --write-out '%{http_code} in %{time_total}s' --max-time 30 \
    --header 'Host: veganadda.com' --header 'X-Forwarded-Proto: https' --header 'Accept: text/html' \
    "http://$binding$path") || status="failed ($status)"
  echo "Warm-up $path: $status"
done
