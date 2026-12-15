if [ -z "${IMG_TAG}" ]; then
  IMG_TAG='v7.5.0'
fi

echo Using image tag $IMG_TAG

if [ ! -f "sb.json" ]
then
  echo Configuration file sb.json not found.
  exit
fi

# Items that require persistence
#   sb.json
#   logs/
#   scripts/

# Argument order matters!

docker run \
  -p 8000:8000 \
  -p 9000:9000 \
  -t \
  -i \
  -e "TERM=xterm-256color" \
  -v ./sb.json:/app/sb.json \
  -v ./logs/:/app/logs/ \
  -v ./scripts/:/app/scripts/ \
  jchristn77/switchboard:$IMG_TAG

