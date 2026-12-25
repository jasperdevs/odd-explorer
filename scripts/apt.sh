#!/bin/bash
# Installs packages on a Linux runner. A slow mirror gets another try instead of taking the time of the whole job.
options="-q -o Acquire::Retries=3 -o Acquire::http::Timeout=20 -o Acquire::https::Timeout=20"
for try in 1 2 3; do
  sudo timeout 90 apt-get $options update
  sudo timeout 240 apt-get $options install -y "$@" && exit 0
  echo "Try $try did not work"
  sudo dpkg --configure -a
done
exit 1
