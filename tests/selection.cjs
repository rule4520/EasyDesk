// Exercise the native WebView2 Windows clients against a running synthetic lab.
const {spawnSync}=require('node:child_process');
if(!process.argv[2])throw Error('Provide the isolated --signal-test folder.');
const result=spawnSync('dotnet',['tests/bin/Release/net10.0-windows/EasyDesk.Tests.dll','--windows-lab',process.argv[2]],{stdio:'inherit',windowsHide:true});
process.exitCode=result.status??1;
