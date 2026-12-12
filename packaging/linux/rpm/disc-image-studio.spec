# RPM spec for the disc-image-studio Linux CLI package.
# Build (after packaging/linux/build-linux-packages.sh has produced dist/):
#   rpmbuild --define "_sourcedir $PWD/dist" --define "_topdir $PWD/rpm/_top" -bb packaging/linux/rpm/disc-image-studio.spec
%ifarch x86_64
%global target_rid linux-x64
%endif
%ifarch aarch64
%global target_rid linux-arm64
%endif

Name:           disc-image-studio
Version:        1.8.0
Release:        1%{?dist}
Summary:        Generate optically visible images (engravings) for CD/DVD/Blu-ray discs
License:        GPL-3.0-or-later
URL:            https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio
Source0:        disc-image-studio-linux-%{version}-%{target_rid}.tar.gz

%description
Disc Image Studio writes ordinary data to an optical disc so that the
reflected light forms a visible picture on the read/write side of the disc.
This package provides the experimental Linux CLI: an offline generator for
WAV/CUE, RAW, ISO and sector-accurate disc images, plus a disc-burn helper
wrapping wodim/cdrdao/growisofs. The upstream project targets Windows; the
CLI never touches the drive itself.

%prep
%setup -q -n usr

%build
# prebuilt self-contained .NET binary; nothing to compile

%install
install -d %{buildroot}%{_bindir} %{buildroot}%{_mandir}/man1 \
         %{buildroot}%{_datadir}/bash-completion/completions \
         %{buildroot}%{_datadir}/zsh/site-functions \
         %{buildroot}%{_docdir}/%{name}
cp -a bin/disc-image-studio bin/disc-burn %{buildroot}%{_bindir}/
[ -f bin/disc-image-studio-web ] && cp -a bin/disc-image-studio-web %{buildroot}%{_bindir}/
cp -a share/man/man1/disc-image-studio.1.gz %{buildroot}%{_mandir}/man1/
cp -a share/bash-completion/completions/disc-image-studio \
      %{buildroot}%{_datadir}/bash-completion/completions/
cp -a share/zsh/site-functions/_disc-image-studio \
      %{buildroot}%{_datadir}/zsh/site-functions/
cp -a share/doc/disc-image-studio/* %{buildroot}%{_docdir}/%{name}/

%files
%{_bindir}/disc-image-studio
%{_bindir}/disc-image-studio-web
%{_bindir}/disc-burn
%{_mandir}/man1/disc-image-studio.1*
%{_datadir}/bash-completion/completions/disc-image-studio
%{_datadir}/zsh/site-functions/_disc-image-studio
%license %{_docdir}/%{name}/LICENSE
%doc %{_docdir}/%{name}/

%changelog
* Sat Dec 12 2026 flykhan <flykhan@users.noreply.github.com> - 1.8.0-1
- Initial Linux packaging (FHS layout, man page, completions, disc-burn)
