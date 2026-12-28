@echo off
setlocal
set "CHANNEL=release"
set "BUILD_SYMBOLS=RELEASE"
set "OUT=%~dp0bin-release"
if not "%~1"=="" set "OUT=%~f1"
if exist "%OUT%" (echo Use a fresh output directory & exit /b 2)
set "WV=%~dp0vendor\WebView2-1.0.4314.35"
set "CSC_EXTRA=/define:%BUILD_SYMBOLS% /reference:Accessibility.dll /reference:System.Security.dll /reference:System.Runtime.WindowsRuntime.dll /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationTypes.dll" /reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\Microsoft.VisualBasic.dll /reference:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll"
set EXTRA="%~dp0LiveUiTheme.cs" "%~dp0LiveUiHub.cs" "%~dp0DistributionPolicy.cs" "%~dp0AppUpdate.cs" "%~dp0Notifications.cs" "%~dp0Activity.cs" "%~dp0StandaloneZip.cs" "%~dp0StandaloneConflicts.cs" "%~dp0Dedicated.cs" "%~dp0DedicatedVoiceDialog.cs" "%~dp0LocalDeltaImport.cs"
if not exist "%OUT%" mkdir "%OUT%"
xcopy /e /i /y "%~dp0..\Launcher\bin\assets" "%OUT%\assets" >nul
if errorlevel 1 exit /b %errorlevel%
xcopy /e /i /y "%~dp0..\Launcher\ui-hub\assets" "%OUT%\assets\ui-hub\assets" >nul
if errorlevel 1 exit /b 1
xcopy /e /i /y "%~dp0ui-hub" "%OUT%\assets\ui-hub" >nul
if errorlevel 1 exit /b %errorlevel%
rem progress.html is embedded below as CampaignHangar.Progress; the build helper is not a runtime asset.
if exist "%OUT%\assets\ui-hub\progress.html" del /q "%OUT%\assets\ui-hub\progress.html"
if exist "%OUT%\assets\ui-hub\assets\case20-unified-20261113\build-ui-assets.ps1" del /q "%OUT%\assets\ui-hub\assets\case20-unified-20261113\build-ui-assets.ps1"
if not exist "%OUT%\.build" mkdir "%OUT%\.build"
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /out:"%OUT%\.build\GeneratePackageFiles.exe" "%~dp0GeneratePackageFiles.cs"
if errorlevel 1 exit /b %errorlevel%
"%OUT%\.build\GeneratePackageFiles.exe" "%OUT%\assets\ui-hub" "%OUT%\package-files.g.cs" "%CHANNEL%" "%~dp0UpdateUiContract.txt" "" "%OUT%\assets\ui-hub"
if errorlevel 1 exit /b %errorlevel%
set EXTRA=%EXTRA% "%~dp0EmbeddedUi.cs" /resource:"%OUT%\.build\embedded-ui.bin",CampaignHangar.EmbeddedUi "%OUT%\package-files.g.cs" "%~dp0WorkWindow.cs" /resource:"%~dp0ui-hub\progress.html",CampaignHangar.Progress
set EXTRA2="%~dp0BankSafety.cs" "%~dp0UnlinkedBanks.cs" "%~dp0UnlinkedBankDialog.cs" "%~dp0UnlinkedBankUi.cs" "%~dp0BankObservation.cs" "%~dp0BankObservationUi.cs" "%~dp0CcmBankScope.cs" "%~dp0CcmBankCustody.cs" "%~dp0BankLogicalDigest.cs" "%~dp0CampaignMissionGuard.cs" "%~dp0BankMissionGate.cs" "%~dp0MissionPlaytimeGate.cs" "%~dp0ProcessTimeStore.cs" "%~dp0BankAutoConnect.cs" "%~dp0BankPlacement.cs" "%~dp0TwoAndTwoApplication.cs"
set EXTRA3="%~dp0BankConnectionHealth.cs" "%~dp0BankQuarantineRecovery.cs" "%~dp0BankHandoffSafety.cs" "%~dp0BankConflictPreservation.cs" "%~dp0OutgoingBankOwnerDialog.cs" "%~dp0HubVersionFacts.cs"
copy /y "%WV%\Microsoft.Web.WebView2.Core.dll" "%OUT%\Microsoft.Web.WebView2.Core.dll" >nul
if errorlevel 1 exit /b %errorlevel%
copy /y "%WV%\Microsoft.Web.WebView2.WinForms.dll" "%OUT%\Microsoft.Web.WebView2.WinForms.dll" >nul
if errorlevel 1 exit /b %errorlevel%
copy /y "%WV%\WebView2Loader.dll" "%OUT%\WebView2Loader.dll" >nul
if errorlevel 1 exit /b %errorlevel%
copy /y "%WV%\LICENSE.txt" "%OUT%\WebView2-LICENSE.txt" >nul
if errorlevel 1 exit /b %errorlevel%
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0verify-webview-runtime.ps1" -Directory "%OUT%"
if errorlevel 1 exit /b 2
rem Official upstream x64 payload, SHA verified against the author's release.
rem Release embeds it to preserve the existing updater's package file allowlist.
if not exist "%~dp0vendor\StormLib\StormLib.dll" (echo Missing verified StormLib runtime & exit /b 2)
powershell -NoProfile -Command "if ((Get-FileHash -Algorithm SHA256 -LiteralPath '%~dp0vendor\StormLib\StormLib.dll').Hash -ne '93321F6F030BE5D7D79EB4CBF433D6EF7E83CE20D47D8963717F207D54AFBE16') { exit 2 }"
if errorlevel 1 (echo Unverified StormLib runtime & exit /b 2)
set "CSC_RESPONSE=%OUT%\campaign-compile.rsp"
>"%CSC_RESPONSE%" echo %CSC_EXTRA% /nologo /target:winexe /platform:x64 /utf8output /win32manifest:"%~dp0app.manifest" /win32icon:"%OUT%\assets\archive.ico" /out:"%OUT%\CampaignHangar.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Xml.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:"%OUT%\Microsoft.Web.WebView2.Core.dll" /reference:"%OUT%\Microsoft.Web.WebView2.WinForms.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" "%~dp0Core.cs" "%~dp0ApplyModes.cs" "%~dp0VanillaCcm.cs" "%~dp0Storage.cs" "%~dp0Catalogue.cs" "%~dp0Program.cs" "%~dp0Shell.cs" "%~dp0InstalledView.cs" "%~dp0ThumbnailStore.cs" "%~dp0Visuals.cs" "%~dp0ArchiveRuntime.cs" "%~dp0ArchiveView.cs" "%~dp0DistributionView.cs" "%~dp0ZipDropTarget.cs" "%~dp0SiteMatcher.cs" "%~dp0SitePicker.cs"
>>"%CSC_RESPONSE%" echo %EXTRA% "%~dp0ExternalRootOverlay.cs" "%~dp0HangarDiagnostics.cs" /reference:System.Management.dll /reference:System.Xml.Linq.dll
>>"%CSC_RESPONSE%" echo "%~dp0StorageRelocation.cs" "%~dp0StorageCrossRelocation.cs" "%~dp0PinnedInstallMetadata.cs" "%~dp0InstallWorkScope.cs"
>>"%CSC_RESPONSE%" echo %EXTRA2%
>>"%CSC_RESPONSE%" echo %EXTRA3%
>>"%CSC_RESPONSE%" echo "%~dp0VanillaCcmRecovery.cs" "%~dp0CcmApplyRecovery.cs" "%~dp0CcmRecoveryControls.cs"
>>"%CSC_RESPONSE%" echo "%~dp0BrowserWorkPaths.cs" "%~dp0ResetOwnedArtifact.cs" "%~dp0VerifiedRecycle.cs"
>>"%CSC_RESPONSE%" echo "%~dp0Case20V98LiveGame.cs"
>>"%CSC_RESPONSE%" echo "%~dp0AuthorInstallProgress.cs"
>>"%CSC_RESPONSE%" echo "%~dp0Case20V101CcmLive.cs" "%~dp0CcmCampaignLaunch.cs" "%~dp0CcmContinueNavigator.cs" "%~dp0CcmMissionTelemetry.cs" "%~dp0CcmMenuSignatures.cs"
>>"%CSC_RESPONSE%" echo "%~dp0NativeMpqRuntime.cs" /resource:"%~dp0vendor\StormLib\StormLib.dll",CampaignHangar.StormLib.x64
>>"%CSC_RESPONSE%" echo "%~dp0CampaignPresentation.cs"
>>"%CSC_RESPONSE%" echo "%~dp0AppUninstall.cs"
>>"%CSC_RESPONSE%" echo "%~dp0CcmLaunchExtensions.cs" "%~dp0CcmMenuOcr.cs" "%~dp0CcmSaveResume.cs" "%~dp0CcmDirectLaunch.cs" "%~dp0CcmReadinessProof.cs" "%~dp0CcmDirectLogin.cs" "%~dp0CcmDirectLoginVisual.cs" "%~dp0CcmLoginGeometry.cs" "%~dp0CcmLaunchProgress.cs" "%~dp0CcmBackgroundCapture.cs" "%~dp0CcmBattleNetProductNavigation.cs"
>>"%CSC_RESPONSE%" echo "%~dp0ManagedCleanup.cs" "%~dp0ManagedCleanupOptions.cs" "%~dp0RecordedBankCleanup.cs"
>>"%CSC_RESPONSE%" echo "%~dp0AuthorSourcePatch.cs" "%~dp0AuthorOriginalBrowser.cs" "%~dp0NewTimeCombinedSource.cs" "%~dp0SiteAuthorSource.cs"
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @"%CSC_RESPONSE%"
if errorlevel 1 exit /b %errorlevel%
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:%BUILD_SYMBOLS%,RECOVERY_WORKER /nologo /target:winexe /platform:x64 /utf8output /out:"%OUT%\CampaignHangarUpdater.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%~dp0AppUpdate.cs" "%~dp0AppUpdater.cs" "%~dp0AppUninstall.cs" "%OUT%\package-files.g.cs"
if errorlevel 1 exit /b %errorlevel%
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:%BUILD_SYMBOLS% /nologo /target:winexe /platform:x64 /utf8output /out:"%OUT%\CampaignHangarSetup.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%~dp0ArchiveRuntime.cs" "%~dp0Setup.cs" "%~dp0AppUpdate.cs" "%~dp0AppUninstall.cs" "%OUT%\package-files.g.cs"
if errorlevel 1 exit /b %errorlevel%
copy /y "%~dp0THIRD-PARTY-NOTICES.txt" "%OUT%\THIRD-PARTY-NOTICES.txt" >nul
if errorlevel 1 exit /b 2
copy /y "%~dp0App.config" "%OUT%\CampaignHangar.exe.config" >nul
if errorlevel 1 exit /b 2
echo Built: %OUT%\CampaignHangar.exe
