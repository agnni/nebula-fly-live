set -ex
which cl link make nasm
make --version
nasm -v
sh ./configure --toolchain=msvc --extra-cflags=-MD --arch=x86_64 --target-os=win64 --enable-shared --disable-static --enable-version3 --disable-debug --disable-doc --disable-autodetect --disable-network --disable-avdevice --disable-devices --disable-hwaccels --disable-d3d11va --disable-d3d12va --disable-dxva2 --disable-mediafoundation --disable-everything --disable-programs --enable-ffmpeg --enable-avfilter --enable-swscale --enable-swresample --enable-decoder=h264,rawvideo,mpeg4 --enable-parser=h264,mpeg4video --enable-encoder=mpeg4,rawvideo --enable-protocol=file,pipe --enable-muxer=mp4,rawvideo,framemd5 --enable-demuxer=h264,rawvideo,mov --enable-filter=scale,format --extra-version=nebula-min2
make -j6 V=1 REVISION=n8.1.4-43-gfc652537fd
