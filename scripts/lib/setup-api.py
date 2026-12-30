#!/usr/bin/env python3
"""Finish platform setup through the setup API when no PlatformAdmin exists."""
import argparse
import http.cookiejar
import json
import ssl
import sys
import urllib.error
import urllib.request


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', required=True)
    parser.add_argument('--certificate')
    parser.add_argument('--login', required=True)
    parser.add_argument('--password', required=True)
    parser.add_argument('--email', required=True)
    parser.add_argument('--name', default='Platform Admin')
    options = parser.parse_args()
    origin = options.server.rstrip('/')
    context = ssl.create_default_context(cafile=options.certificate) if options.certificate else None
    handler = urllib.request.HTTPSHandler(context=context) if context else urllib.request.HTTPSHandler()
    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()), handler)

    def call(method, path, payload=None):
        data = None if payload is None else json.dumps(payload).encode()
        headers = {'Accept': 'application/json'}
        if data is not None:
            headers['Content-Type'] = 'application/json'
        if method != 'GET':
            request = urllib.request.Request(origin + '/api/auth/antiforgery', headers={'Accept': 'application/json'})
            with opener.open(request, timeout=30) as response:
                headers['X-CSRF-TOKEN'] = json.load(response)['requestToken']
        request = urllib.request.Request(origin + path, data=data, headers=headers, method=method)
        with opener.open(request, timeout=120) as response:
            body = response.read()
            return json.loads(body) if body else None

    if not call('GET', '/api/setup/status').get('required'):
        print('Setup already complete.')
        return 0
    started = call('POST', '/api/setup/start')
    try:
        call('POST', '/api/setup/finish', {
            'attemptId': started['attemptId'],
            'displayName': options.name,
            'loginIdentifier': options.login,
            'email': options.email,
            'password': options.password,
            'confirmed': True,
        })
    except urllib.error.HTTPError as error:
        if error.code != 409:
            raise
        print('Setup already complete.')
        return 0
    print('Setup complete.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
