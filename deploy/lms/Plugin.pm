# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

package Plugins::LuxDSP::Plugin;

# LMS loads custom-convert.conf from the folder of every enabled plugin, so the
# conversion rules for LuxPlayer apply as soon as the plugin is enabled.
# Outside Docker the plugin can also install LuxDSP and run it as a child
# process of LMS.

use strict;

use base qw(Slim::Plugin::Base);

use Slim::Utils::Log;
use Slim::Utils::OSDetect;

my $log = Slim::Utils::Log->addLogCategory({
	'category'     => 'plugin.luxdsp',
	'defaultLevel' => 'WARN',
	'description'  => 'PLUGIN_LUXDSP',
});

# On LMS in Docker the plugin provides only the conversion rules.
sub isDocker {
	return Slim::Utils::OSDetect::getOS()->isa('Slim::Utils::OS::Docker') ? 1 : 0;
}

sub initPlugin {
	my $class = shift;

	$class->SUPER::initPlugin(@_);

	if (!isDocker()) {
		require Plugins::LuxDSP::Server;
		Plugins::LuxDSP::Server->init;
	}

	if (main::WEBUI) {
		require Plugins::LuxDSP::Settings;
		Plugins::LuxDSP::Settings->new;
	}
}

sub shutdownPlugin {
	Plugins::LuxDSP::Server->shutdown if !isDocker();
}

1;
