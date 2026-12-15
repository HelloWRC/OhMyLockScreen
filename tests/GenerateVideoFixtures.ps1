param([string]$Output = "$PSScriptRoot/../artifacts/video-fixtures")
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $Output -Force | Out-Null
$alpha = 'color=red:s=96x64:r=30:d=0.5,format=rgba,geq=r=255:g=0:b=0:a=if(lt(X\,32)\,0\,if(lt(X\,64)\,128\,255))'
function New-VideoFixture([string]$Name, [string]$Source, [string[]]$Options) {
    & ffmpeg -nostdin -hide_banner -loglevel error -y -f lavfi -i $Source @Options (Join-Path $Output $Name)
    if ($LASTEXITCODE) { throw "ffmpeg failed for $Name" }
}
New-VideoFixture 'vp8.webm' $alpha @('-c:v','libvpx','-auto-alt-ref','0','-pix_fmt','yuva420p')
New-VideoFixture 'vp9.webm' $alpha @('-c:v','libvpx-vp9','-lossless','1','-pix_fmt','yuva420p')
$alphaHw = 'color=red:s=256x130:r=30:d=0.5,format=rgba,geq=r=255:g=0:b=0:a=if(lt(X\,85)\,0\,if(lt(X\,170)\,128\,255))'
New-VideoFixture 'vp9-hw.webm' $alphaHw @('-c:v','libvpx-vp9','-b:v','1M','-pix_fmt','yuva420p')
New-VideoFixture 'prores.mov' $alpha @('-c:v','prores_ks','-profile:v','4444','-pix_fmt','yuva444p10le')
New-VideoFixture 'prores12.mov' $alpha @('-c:v','prores_ks','-profile:v','4444xq','-pix_fmt','yuva444p12le')
New-VideoFixture 'qtrle.mov' $alpha @('-c:v','qtrle','-pix_fmt','argb')
$test = 'testsrc2=s=160x96:r=30:d=0.5'
New-VideoFixture 'hevc.mkv' $test @('-c:v','libx265','-x265-params','log-level=error')
New-VideoFixture 'av1.mkv' $test @('-c:v','libaom-av1','-cpu-used','8')
New-VideoFixture 'wmv.wmv' $test @('-c:v','wmv2')
New-VideoFixture 'mpeg.mpg' $test @('-c:v','mpeg2video')
New-VideoFixture 'theora.ogv' $test @('-c:v','libtheora')
New-VideoFixture 'short.mp4' $test @('-f','lavfi','-i','sine=frequency=440:duration=0.5','-c:a','aac','-c:v','libx264')
New-VideoFixture 'silent.mp4' $test @('-f','lavfi','-i','anullsrc=r=48000:cl=stereo:d=0.5','-c:a','aac','-c:v','libx264')
New-VideoFixture 'silent.mkv' $test @('-f','lavfi','-i','anullsrc=r=44100:cl=mono:d=0.5','-c:a','aac','-c:v','libx264')
New-VideoFixture 'fullhd.mp4' 'testsrc2=s=1920x1080:r=60:d=3' @('-c:v','libx264','-preset','veryfast')
New-VideoFixture 'vfr.mp4' 'testsrc2=s=160x96:r=30:d=1' @('-vf','select=lt(n\,10)+not(mod(n\,3))','-fps_mode','vfr','-c:v','libx264')
New-VideoFixture 'wide.mp4' $test @('-vf','setsar=4/3','-c:v','libx264')
& ffmpeg -nostdin -hide_banner -loglevel error -y -display_rotation 90 -i (Join-Path $Output 'wide.mp4') -c copy (Join-Path $Output 'rotated.mp4')
if ($LASTEXITCODE) { throw 'Rotation metadata fixture failed' }
