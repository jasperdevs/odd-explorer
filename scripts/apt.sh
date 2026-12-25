#!/bin/bash
# Installs packages on a Linux runner. A slow mirror gets another try instead of taking the time of the whole job:
# what has arrived stays, and from the second try on it comes from the servers of Ubuntu instead of the mirror of the runners.
options="-q -o Acquire::Retries=3 -o Acquire::http::Timeout=20 -o Acquire::https::Timeout=20"
case " $* " in *" xvfb "*) set -- "$@" xauth;; esac # xvfb-run needs it, and only recommends it
for try in 1 2 3 4; do
  if [ $try = 2 ]; then
    sudo sed -i 's#http://azure\.archive\.ubuntu\.com#http://archive.ubuntu.com#g; s#mirror+file:/etc/apt/apt-mirrors\.txt#http://archive.ubuntu.com/ubuntu#g' /etc/apt/apt-mirrors.txt /etc/apt/sources.list $(ls /etc/apt/sources.list.d/*.list /etc/apt/sources.list.d/*.sources 2>/dev/null)
  fi
  sudo timeout 120 apt-get $options update
  sudo timeout 300 apt-get $options install -y --no-install-recommends "$@" && exit 0
  echo "Try $try did not work"
  sudo dpkg --configure -a
done
exit 1
