# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

package Plugins::LuxDSP::Settings;

use strict;

use base qw(Slim::Web::Settings);

use Slim::Utils::Prefs;

my $prefs    = preferences('plugin.luxdsp');
my $lmsPrefs = preferences('server');

sub name { 'PLUGIN_LUXDSP' }

sub page { 'plugins/LuxDSP/settings/basic.html' }

sub prefs {
	return Plugins::LuxDSP::Plugin::isDocker() ? () : ($prefs, 'autorun');
}

sub handler {
	my ($class, $client, $params, @args) = @_;

	# The settings form always posts saveSettings: an action button must not save
	# the preferences as well, since the form does not show all of them in every state.
	if (grep { $params->{$_} } qw(restoreRules installServer checkUpdate startServer stopServer)) {
		delete $params->{saveSettings};
	}

	# Settings > Advanced > File Types keeps the rules it disables in disabledformats,
	# as input-output-player-id with an index after a duplicate: enabling every rule
	# of the luxplayer model again restores the conversion rules of the plugin.
	if ($params->{restoreRules}) {
		$lmsPrefs->set('disabledformats', [ grep { (split /-/)[2] ne 'luxplayer' } @{ $lmsPrefs->get('disabledformats') } ]);
	}

	if (Plugins::LuxDSP::Plugin::isDocker()) {
		$params->{docker} = 1;
		return $class->SUPER::handler($client, $params, @args);
	}

	my $server = 'Plugins::LuxDSP::Server';

	# An unchecked box posts nothing, and an undefined preference returns to its default.
	$params->{pref_autorun} ||= 0 if $params->{saveSettings};

	if ($params->{installServer}) {
		$server->install;
	}
	elsif ($params->{checkUpdate}) {
		$server->checkLatest;
	}
	elsif ($params->{startServer}) {
		$server->start;
	}
	elsif ($params->{stopServer}) {
		$server->stop;
	}

	my ($host, $port) = $server->listenAddress;

	$params->{platform}         = $server->platform;
	$params->{installed}        = $server->installed;
	$params->{installedVersion} = $server->installedVersion;
	$params->{latestVersion}    = $server->latestVersion;
	$params->{task}             = $server->task;
	$params->{lastError}        = $server->lastError;
	$params->{running}          = $server->alive;
	$params->{health}           = $server->health;
	$params->{uiHost}           = $host =~ /^(?:0\.0\.0\.0|::)$/ ? '' : ($host =~ /:/ ? "[$host]" : $host);
	$params->{uiPort}           = $port;

	return $class->SUPER::handler($client, $params, @args);
}

1;
