#define AppVersion "2.1.1"
#define FfmpegVersion "9.0.2"
#define FfmpegFolder "ffmpeg-" + FfmpegVersion + "-essentials_build"
#define FfmpegArchive FfmpegFolder + ".zip"

[Setup]
AppId={{30D7C0E4-86B2-417F-8E2E-C56627F30716}
AppName=轻听 QingTing
AppVersion={#AppVersion}
AppPublisher=QingTing
AppPublisherURL=https://github.com/pengshihan538/qingting-music
AppSupportURL=https://github.com/pengshihan538/qingting-music/issues
AppMutex=Local\QingTingMusicDesktopV1
DefaultDirName={localappdata}\Programs\QingTingMusic
DefaultGroupName=轻听
AllowNoIcons=yes
UninstallDisplayIcon={app}\轻听.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\src\logo.ico
ArchiveExtraction=full
OutputDir=..\dist
OutputBaseFilename=QingTing-{#AppVersion}-Windows-x64-Setup
Compression=lzma2
SolidCompression=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"

[Files]
Source: "..\dist\app\轻听.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{tmp}\{#FfmpegFolder}\bin\ffmpeg.exe"; DestDir: "{app}\tools"; Flags: external ignoreversion; ExternalSize: 105423872
Source: "{tmp}\{#FfmpegFolder}\LICENSE"; DestDir: "{app}\tools"; DestName: "FFmpeg-LICENSE.txt"; Flags: external ignoreversion; ExternalSize: 35147

[Icons]
Name: "{group}\轻听"; Filename: "{app}\轻听.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\轻听"; Filename: "{app}\轻听.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\轻听.exe"; Description: "Open QingTing"; Flags: nowait postinstall skipifsilent

[Code]
const
  FfmpegUrl = 'https://github.com/GyanD/codexffmpeg/releases/download/{#FfmpegVersion}/{#FfmpegArchive}';
  FfmpegSha256 = '60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba';

var
  DownloadPage: TDownloadWizardPage;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage('Downloading FFmpeg',
    'Setup downloads and verifies FFmpeg from its publisher.', nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ArchivePath: String;
begin
  Result := '';
  DownloadPage.Clear;
  DownloadPage.Add(FfmpegUrl, '{#FfmpegArchive}', FfmpegSha256);
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
      ArchivePath := ExpandConstant('{tmp}\{#FfmpegArchive}');
      ExtractArchive(ArchivePath, ExpandConstant('{tmp}'), '', True, nil);
      if not FileExists(ExpandConstant('{tmp}\{#FfmpegFolder}\bin\ffmpeg.exe')) then
        Result := 'The FFmpeg archive did not contain the required executable.';
    except
      Result := 'FFmpeg setup failed. Check your connection and try again.' + #13#10 + GetExceptionMessage;
    end;
  finally
    DownloadPage.Hide;
  end;
end;
