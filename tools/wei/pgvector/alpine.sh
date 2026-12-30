#!/bin/sh
# 編 Alpine 的 pgvector：在 .NET SDK 的 Alpine 容器裡跑（build.sh 叫的），x64 的機器也編得出 ARM64 的（Docker Desktop 帶 QEMU）
# 用法：sh alpine.sh <平台> <Alpine 的架構> <原始碼的 tar.gz> <放到哪裡>
set -eu
root=/r
mkdir -p $root/etc/apk/keys $root/headers $root/source
cp "/usr/share/apk/keys/$2"/* $root/etc/apk/keys/
cp /etc/apk/repositories $root/etc/apk/
apk add -U -q --arch "$2" --root $root --initdb --no-cache --no-scripts alpine-baselayout busybox gcc musl-dev
(cd $root/headers && apk fetch -q --arch "$2" --root $root --no-cache postgresql18-dev && tar xzf ./*.apk 2>/dev/null)
tar xzf "$3" -C $root/source --strip-components=1
# 不用 -march=native：編的這台有的指令集，使用者的電腦不一定有
chroot $root /usr/bin/gcc -O2 -ftree-vectorize -fassociative-math -fno-signed-zeros -fno-trapping-math -fvisibility=hidden -fPIC -shared -s \
  -D_GNU_SOURCE -DFLT16_MAX=__FLT16_MAX__ -I/source/src -I/headers/usr/include/postgresql/18/server \
  $(cd $root && ls source/src/*.c | sed 's#^#/#') -lm -o /vector.so
cp $root/vector.so "$4/$1/"
