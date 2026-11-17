#!/bin/sh
set -eu
/usr/bin/docker run --rm --name hpm-certbot-renew \
  -v /etc/letsencrypt:/etc/letsencrypt \
  -v /var/lib/hpm-acme:/var/www/acme \
  certbot/certbot@sha256:c5698da859429ccee0fcc299a8000368198222d1f9e789ab6e388b491e8ce06d \
  renew --non-interactive "$@"
/usr/bin/docker exec primehpm-nginx nginx -t
/usr/bin/docker exec primehpm-nginx nginx -s reload
