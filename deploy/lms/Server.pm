# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

package Plugins::LuxDSP::Server;

# Installs LuxDSP from the GitHub releases and runs it as a child
# process of LMS.
#
# The release zip for the platform holds luxdsp, sox_ng2 next to it and the
# built UI in wwwroot/. It is extracted into the LMS cache folder, outside the
# plugin folder that LMS replaces on every plugin update; the LuxDSP database
# stays in a folder of its own under the LMS preferences. LuxDSP is updated
# only when the user asks for it.

use strict;

use File::Path qw(mkpath rmtree);
use File::Spec::Functions qw(catdir catfile);
use JSON::XS::VersionOneAndTwo;
use Proc::Background;

use Slim::Networking::SimpleAsyncHTTP;
use Slim::Utils::Log;
use Slim::Utils::OSDetect;
use Slim::Utils::Prefs;
use Slim::Utils::Strings qw(string);
use Slim::Utils::Timers;

use constant WATCHDOG_INTERVAL => 30;
use constant DEFAULT_BIND      => '0.0.0.0:8790';
use constant FIREWALL_RULE     => 'LuxDSP';

my $log         = logger('plugin.luxdsp');
my $prefs       = preferences('plugin.luxdsp');
my $lmsPrefs = preferences('server');

$prefs->init({
	autorun          => 1,
	installedVersion => '',
	# Not shown in the settings: they point the plugin at a different release
	# server with the same layout as GitHub.
	releaseBaseUrl   => 'https://github.com/LuxHPA/luxdsp',
	releaseApiUrl    => 'https://api.github.com/repos/LuxHPA/luxdsp',
});

my $process;
my $wanted = 0;
my $health;
my $latestVersion;
my $task;
my $lastError;
my $firewallChecked;

sub init {
	my $class = shift;

	rmtree(stagingDir()) if -d stagingDir();
	unlink downloadFile() if -e downloadFile();

	$class->start if $prefs->get('autorun') && $class->installed;
}

sub shutdown {
	my $class = shift;

	Slim::Utils::Timers::killTimers($class, \&_watchdog);
	Slim::Utils::Timers::killTimers($class, \&_checkHealth);
	_terminate();
}

# The release platform name of this LMS installation, undef when the release has no build for it.
sub platform {
	my $os   = Slim::Utils::OSDetect::details();
	my $arch = $os->{osArch} || '';
	my $name = $os->{os} || '';

	if ($name eq 'Linux') {
		return 'linux-x86_64' if $arch =~ /^(?:x86_64|amd64)/i;
		return 'linux-arm64'  if $arch =~ /^(?:aarch64|arm64)/i;
	}
	elsif ($name eq 'Unix' && ($os->{osName} || '') =~ /freebsd/i) {
		return 'freebsd-x86_64' if $arch =~ /^(?:x86_64|amd64)/i;
	}
	elsif ($name eq 'Darwin') {
		# Under Rosetta LMS runs as x86_64 on an Apple Silicon machine.
		return 'macos-arm64'  if $arch =~ /arm64|Rosetta/i;
		return 'macos-x86_64' if $arch =~ /x86_64/i;
	}
	elsif ($name eq 'Windows') {
		return $arch =~ /ARM64/i ? 'windows-arm64' : 'windows-x86_64';
	}

	return;
}

sub isWindows {
	return (Slim::Utils::OSDetect::details()->{os} || '') eq 'Windows';
}

sub _rootDir      { catdir($lmsPrefs->get('cachedir'), 'LuxDSP') }
sub installDir    { catdir(_rootDir(), 'server') }
sub stagingDir    { catdir(_rootDir(), 'server.new') }
sub _previousDir  { catdir(_rootDir(), 'server.old') }
sub downloadFile  { catfile(_rootDir(), 'download.zip') }
sub dataDir       { catdir(Slim::Utils::OSDetect::dirsFor('prefs'), 'LuxDSP') }
sub logFile       { catfile(Slim::Utils::OSDetect::dirsFor('log'), 'luxdsp.log') }
sub _exeName      { isWindows() ? 'luxdsp.exe' : 'luxdsp' }
sub _soxName      { isWindows() ? 'sox_ng2.exe' : 'sox_ng2' }
sub executable    { catfile(installDir(), _exeName()) }

sub installed {
	return -f executable() && $prefs->get('installedVersion') ? 1 : 0;
}

sub installedVersion { $prefs->get('installedVersion') }
sub latestVersion    { $latestVersion }
sub task             { $task }
sub lastError        { $lastError }
sub health           { $health }

sub alive {
	return $process && $process->alive ? 1 : 0;
}

# The address LuxDSP serves its UI on. The plugin starts LuxDSP on all
# interfaces, so the UI and the players are reachable from the network; a
# LUXDSP_BIND in the environment LMS runs with takes precedence.
sub listenAddress {
	my $bind = $ENV{LUXDSP_BIND} || DEFAULT_BIND;
	my ($host, $port) = $bind =~ /^\[?([^\]]*?)\]?:(\d+)$/;
	return ($host || '127.0.0.1', $port || 8790);
}

sub start {
	my $class = shift;

	return 1 if alive();

	my $exe = executable();
	if (!-f $exe) {
		$log->warn("LuxDSP not installed: $exe");
		return 0;
	}

	mkpath(dataDir()) unless -d dataDir();
	_allowThroughFirewall($exe);

	# LuxDSP writes its log to logFile() and rotates it; what it also writes
	# to stdout and stderr goes to the null device. LMS ties STDERR to its log,
	# and a tied handle cannot be redirected: the tie is lifted while the
	# process is created.
	my $trapper = tied(*STDERR) ? ref(tied(*STDERR)) : undef;
	untie *STDERR if $trapper;

	# Proc::Background reports a failed start with a warning and an undef object.
	my $error = '';

	eval {
		local $SIG{__WARN__}         = sub { $error .= $_[0] };
		local $ENV{LUXDSP_DATA_DIR} = dataDir();
		local $ENV{LUXDSP_LOG_FILE} = logFile();
		# LuxDSP extracts its native libraries at startup; the folder of
		# LuxDSP is writable by the user LMS runs as, which may have no home.
		local $ENV{DOTNET_BUNDLE_EXTRACT_BASE_DIR} = catdir(installDir(), 'extract');
		local $ENV{LUXDSP_BIND} = $ENV{LUXDSP_BIND} || DEFAULT_BIND;
		# LMS points ICU_DATA to the ICU data of its SQLite collation, which the
		# ICU of .NET cannot load: LuxDSP finds its own.
		delete local $ENV{ICU_DATA};

		# On Windows a process started without handle options inherits none, and
		# the options make Proc::Background save the handles of LMS first, which
		# fails under the LMS service: it has no standard output.
		$process = Proc::Background->new({
			die_upon_destroy => 1,
			cwd              => dataDir(),
			main::ISWINDOWS ? () : (stdout => undef, stderr => undef),
		}, $exe);
	};
	$error .= $@;

	tie *STDERR, $trapper if $trapper;

	if (!$process) {
		$log->error("unable to start $exe: $error");
		$lastError = string('PLUGIN_LUXDSP_ERROR_START') . " ($error)";
		undef $process;
		return 0;
	}

	main::INFOLOG && $log->info("LuxDSP started: $exe, pid " . $process->pid);

	$wanted = 1;
	undef $health;
	undef $lastError;

	Slim::Utils::Timers::killTimers($class, \&_watchdog);
	Slim::Utils::Timers::setTimer($class, Time::HiRes::time() + 2, \&_checkHealth);
	Slim::Utils::Timers::setTimer($class, Time::HiRes::time() + WATCHDOG_INTERVAL, \&_watchdog);

	return 1;
}

# On Windows the firewall lets in only the programs it has a rule for: the LMS
# installer adds one for its Perl, the plugin adds one for LuxDSP, so the UI and
# the players on the network reach it. Once per LMS run, before the first start.
sub _allowThroughFirewall {
	my $exe = shift;

	return if $firewallChecked || !isWindows();
	$firewallChecked = 1;

	my $rule = FIREWALL_RULE;
	my $shown = `netsh advfirewall firewall show rule name="$rule" dir=in verbose 2>&1`;
	return if index(lc($shown), lc($exe)) >= 0;

	`netsh advfirewall firewall delete rule name="$rule" dir=in 2>&1`;
	my $added = `netsh advfirewall firewall add rule name="$rule" dir=in action=allow program="$exe" enable=yes profile=any 2>&1`;
	if ($?) {
		$log->warn("unable to add the firewall rule for $exe: $added");
	}
	else {
		main::INFOLOG && $log->info("firewall rule added for $exe");
	}
}

sub stop {
	my $class = shift;

	$wanted = 0;
	Slim::Utils::Timers::killTimers($class, \&_watchdog);
	Slim::Utils::Timers::killTimers($class, \&_checkHealth);
	_terminate();
}

# LuxDSP stops on SIGTERM; on Windows Proc::Background ends the process directly.
sub _terminate {
	if ($process && $process->alive) {
		main::INFOLOG && $log->info('stopping LuxDSP, pid ' . $process->pid);
		$process->die('TERM', 5, 'KILL', 2);
	}

	undef $process;
	undef $health;
}

# Restarts LuxDSP if it ended while it should be running, and refreshes its health.
sub _watchdog {
	my $class = shift;

	if ($wanted && !alive()) {
		$log->error('LuxDSP ended, restarting it; see ' . logFile());
		undef $process;
		return if $class->start;
	}

	_checkHealth();

	Slim::Utils::Timers::setTimer($class, Time::HiRes::time() + WATCHDOG_INTERVAL, \&_watchdog);
}

sub _checkHealth {
	return if !alive();

	my ($host, $port) = listenAddress();

	$host = '127.0.0.1' if $host eq '0.0.0.0';
	$host = '::1'       if $host eq '::';
	$host = "[$host]"   if $host =~ /:/;

	Slim::Networking::SimpleAsyncHTTP->new(
		sub {
			my $http = shift;
			my $body = eval { from_json($http->content) };
			$health = $body && $http->code == 200
				? { responding => 1, audioReady => $body->{audio_ready} ? 1 : 0 }
				: { responding => 0 };
		},
		sub {
			$health = { responding => 0 };
		},
		{ timeout => 5 },
	)->get("http://$host:$port/api/health");
}

# Asks the release server for the latest version.
sub checkLatest {
	my ($class, $cb) = @_;

	return if $task;
	$task = 'PLUGIN_LUXDSP_TASK_CHECKING';
	undef $lastError;

	_fetchLatest(sub {
		undef $task;
		$cb->() if $cb;
	});
}

sub _fetchLatest {
	my $cb = shift;

	my $url = $prefs->get('releaseApiUrl') . '/releases/latest';

	Slim::Networking::SimpleAsyncHTTP->new(
		sub {
			my $http = shift;
			my $body = $http->code == 200 ? eval { from_json($http->content) } : undef;
			my $tag  = ref $body eq 'HASH' ? $body->{tag_name} : undef;

			if ($tag && $tag =~ /^[\w.\-]+$/) {
				$latestVersion = $tag;
				eval { $cb->($tag); 1 } or _fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', $@);
			}
			else {
				_fail('PLUGIN_LUXDSP_ERROR_LATEST', "$url: HTTP " . $http->code);
			}
		},
		sub {
			my (undef, $error) = @_;
			_fail('PLUGIN_LUXDSP_ERROR_LATEST', "$url: $error");
		},
		{ timeout => 30 },
	)->get($url, 'Accept' => 'application/vnd.github+json');
}

# Downloads the latest release for this platform, verifies it, and replaces the installed LuxDSP.
sub install {
	my $class = shift;

	return if $task;

	my $platform = platform() || return;

	undef $lastError;
	$task = 'PLUGIN_LUXDSP_TASK_CHECKING';

	_fetchLatest(sub {
		my $tag  = shift;
		my $zip  = "luxdsp-$platform.zip";
		my $base = $prefs->get('releaseBaseUrl') . "/releases/download/$tag";

		$task = 'PLUGIN_LUXDSP_TASK_DOWNLOADING';

		Slim::Networking::SimpleAsyncHTTP->new(
			sub {
				my $http = shift;
				my ($sha256) = $http->code == 200
					? $http->content =~ /^([0-9a-fA-F]{64})\s+\*?\Q$zip\E\s*$/m
					: ();

				if (!$sha256) {
					return _fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', "$base/SHA256SUMS: HTTP " . $http->code . ", $zip");
				}

				eval { _download($class, $tag, "$base/$zip", lc($sha256)); 1 }
					or _fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', $@);
			},
			sub {
				my (undef, $error) = @_;
				_fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', "$base/SHA256SUMS: $error");
			},
			{ timeout => 30 },
		)->get("$base/SHA256SUMS");
	});
}

sub _download {
	my ($class, $tag, $url, $sha256) = @_;

	mkpath(_rootDir()) unless -d _rootDir();
	unlink downloadFile();

	Slim::Networking::SimpleAsyncHTTP->new(
		sub {
			my $http = shift;

			if ($http->code != 200) {
				unlink downloadFile();
				return _fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', "$url: HTTP " . $http->code);
			}

			$task = 'PLUGIN_LUXDSP_TASK_INSTALLING';

			# The timer lets the page show the new step before the blocking work starts.
			Slim::Utils::Timers::setTimer($class, Time::HiRes::time() + 0.1, sub {
				eval { _installDownload($class, $tag, $url, $sha256); 1 }
					or _fail('PLUGIN_LUXDSP_ERROR_EXTRACT', $@);
			});
		},
		sub {
			my (undef, $error) = @_;
			unlink downloadFile();
			_fail('PLUGIN_LUXDSP_ERROR_DOWNLOAD', "$url: $error");
		},
		{ saveAs => downloadFile(), timeout => 300 },
	)->get($url);
}

sub _installDownload {
	my ($class, $tag, $url, $sha256) = @_;

	my $file = downloadFile();

	my $digest = eval {
		require Digest::SHA;
		Digest::SHA->new(256)->addfile($file, 'b')->hexdigest;
	};

	if (!$digest || $digest ne $sha256) {
		unlink $file;
		return _fail('PLUGIN_LUXDSP_ERROR_CHECKSUM', $url . ($@ ? ": $@" : ''));
	}

	my $staging = stagingDir();
	rmtree($staging) if -d $staging;

	my $error = _extract($file, $staging);
	unlink $file;

	if ($error) {
		rmtree($staging);
		return _fail('PLUGIN_LUXDSP_ERROR_EXTRACT', $error);
	}

	my $wasRunning = alive();
	_terminate();

	my $target   = installDir();
	my $previous = _previousDir();
	rmtree($previous) if -d $previous;

	if ((-d $target && !rename($target, $previous)) || !rename($staging, $target)) {
		my $reason = "$!";
		rename($previous, $target) if !-d $target && -d $previous;
		rmtree($staging);
		$class->start if $wasRunning;
		return _fail('PLUGIN_LUXDSP_ERROR_EXTRACT', "$target: $reason");
	}

	rmtree($previous);
	$prefs->set('installedVersion', $tag);
	undef $task;
	undef $lastError;

	main::INFOLOG && $log->info("LuxDSP $tag installed in $target");

	$class->start if $wasRunning || $wanted || $prefs->get('autorun');
}

# Extracts the release zip into $dir after checking its members. Returns an error, or nothing.
sub _extract {
	my ($file, $dir) = @_;

	my $zip = eval { require Archive::Zip; Archive::Zip->new() } || return "Archive::Zip: $@";

	return "$file: unreadable zip" if $zip->read($file) != Archive::Zip::AZ_OK();

	my %names;
	for my $member ($zip->members) {
		my $name = $member->fileName;
		return "$file: unsafe member $name" if $name =~ m{^/|\\|(?:^|/)\.\.(?:/|$)|^[A-Za-z]:};
		$names{$name} = 1;
	}

	for my $required (_exeName(), _soxName(), 'wwwroot/_framework/blazor.web.js') {
		return "$file: $required missing" if !$names{$required};
	}

	mkpath($dir);
	return "$file: extraction failed" if $zip->extractTree('', "$dir/") != Archive::Zip::AZ_OK();

	if (!isWindows()) {
		chmod(0755, map { catfile($dir, $_) } _exeName(), _soxName());
	}

	return;
}

sub _fail {
	my ($token, $detail) = @_;

	$log->error(string($token) . ": $detail");
	$lastError = string($token) . ": $detail";
	undef $task;

	return;
}

1;
