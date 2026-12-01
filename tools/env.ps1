# Dot-source before building:  . .\tools\env.ps1
# The Windows profile path contains non-ASCII characters; JDK's AF_UNIX loopback
# (used by NIO selectors, Gradle, sdkmanager) fails when TEMP is non-ASCII.
$ascii = 'C:\dev\.tmp'
New-Item -ItemType Directory -Force $ascii | Out-Null
$env:TEMP = $ascii
$env:TMP = $ascii
if (-not $env:JAVA_HOME) { $env:JAVA_HOME = [Environment]::GetEnvironmentVariable('JAVA_HOME', 'Machine') }
$env:ANDROID_HOME = 'C:\Android\Sdk'
$env:GRADLE_USER_HOME = 'C:\dev\.gradle'
$env:ANDROID_USER_HOME = 'C:\dev\.android'
$env:PATH = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\platform-tools;C:\Program Files\dotnet;$env:PATH"
