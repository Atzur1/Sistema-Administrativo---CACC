import os
from pathlib import Path
import shutil
import re
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
BASH = shutil.which('bash') if os.name != 'nt' else r'C:\Program Files\Git\bin\bash.exe'


def shell_path(path):
    value = str(path).replace('\\', '/')
    return '/' + value[0].lower() + value[2:] if len(value) > 1 and value[1] == ':' else value


@unittest.skipUnless(BASH and Path(BASH).exists(), 'Bash required')
class DeploymentTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.bin = self.root / 'bin'
        self.bin.mkdir()
        self.log = self.root / 'calls'
        self.env = os.environ.copy()
        self.env.update({
            'PATH': shell_path(self.bin) + ':/usr/bin:/bin',
            'TEST_BIN': shell_path(self.bin),
            'TEST_LOG': shell_path(self.log), 'TEST_TOKEN': 'synthetic-ci-token',
            'CACC_DEPLOY_ENABLED': 'true', 'CI_COMMIT_REF_PROTECTED': 'true',
            'CI_COMMIT_BRANCH': 'main', 'CI_DEFAULT_BRANCH': 'main',
            'CI_PIPELINE_SOURCE': 'push', 'CI_COMMIT_TAG': '',
            'CI_COMMIT_SHA': 'a' * 40, 'CI_REGISTRY': 'registry.example.com',
            'CI_REGISTRY_IMAGE': 'registry.example.com/team/project',
            'CI_REGISTRY_USER': 'gitlab-ci-token', 'CI_JOB_TOKEN': 'synthetic-ci-token',
            'CACC_DEPLOY_HOST': 'server.example.invalid', 'CACC_DEPLOY_USER': 'deploy',
            'CACC_DEPLOY_ROOT': '/srv/cacc-api/staging',
            'CACC_DEPLOY_ENV_FILE': '/etc/cacc/staging.env',
        })
        for variable in ('CACC_DEPLOY_SSH_KEY', 'CACC_DEPLOY_KNOWN_HOSTS'):
            path = self.root / variable
            path.write_text('synthetic-file-content\n')
            self.env[variable] = shell_path(path)
        self.fake('ssh', '''printf 'ssh %s\\n' "$*" >> "$TEST_LOG"
case "$*" in *deploy-remote.sh*) IFS= read -r token; test "$token" = "$TEST_TOKEN" || exit 20; printf 'ssh-stdin-ok\\n' >> "$TEST_LOG";; esac
exit "${TEST_SSH_EXIT:-0}"
''')
        self.fake('scp', 'printf "scp %s\\n" "$*" >> "$TEST_LOG"\nexit "${TEST_SCP_EXIT:-0}"\n')
        self.fake('docker', 'exit 99\n')

    def fake(self, name, body):
        path = self.bin / name
        path.write_text('#!/usr/bin/env bash\nset -eu\n' + body, newline='\n')
        path.chmod(0o755)

    def run_script(self, name, args=(), token=None):
        bootstrap = '''export PATH="$TEST_BIN:/usr/bin:/bin"
for tool in ssh scp docker; do
  [[ "$(command -v "$tool")" == "$TEST_BIN/$tool" ]] || exit 97
done
exec bash "$@"'''
        result = subprocess.run([BASH, '-c', bootstrap, '--', shell_path(ROOT / '.ci' / name), *args], env=self.env, input=token.encode() if token is not None else None, capture_output=True)
        result.stdout = result.stdout.decode()
        result.stderr = result.stderr.decode()
        return result

    def calls(self):
        return self.log.read_text() if self.log.exists() else ''

    def test_wrapper_rejects_unsafe_configuration_before_connection(self):
        cases = {
            'CACC_DEPLOY_ENABLED': 'false', 'CI_COMMIT_REF_PROTECTED': 'false',
            'CI_COMMIT_BRANCH': 'feature', 'CI_COMMIT_TAG': 'v1',
            'CI_PIPELINE_SOURCE': 'merge_request_event', 'CACC_DEPLOY_ENVIRONMENT': '../prod',
            'CACC_DEPLOY_HOST': 'host;bad', 'CACC_DEPLOY_USER': '-root',
            'CACC_DEPLOY_ROOT': '/srv/../etc', 'CACC_DEPLOY_ENV_FILE': '/etc/file bad',
            'CACC_DEPLOY_SSH_PORT': '65536', 'CACC_BACKEND_PORT': '80',
            'CI_COMMIT_SHA': 'latest', 'CI_REGISTRY_IMAGE': 'other.example.com/project',
            'CACC_DEPLOY_SSH_KEY': '/missing/key', 'CACC_DEPLOY_KNOWN_HOSTS': '/missing/hosts',
            'CI_JOB_TOKEN': '',
        }
        for key, value in cases.items():
            with self.subTest(key=key):
                original = self.env.get(key)
                self.env[key] = value
                result = self.run_script('deploy.sh')
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(self.calls(), '')
                self.assertNotIn('synthetic-ci-token', result.stdout + result.stderr)
                if original is None:
                    del self.env[key]
                else:
                    self.env[key] = original

    def test_wrapper_transfers_only_backend_files_and_token_on_stdin(self):
        result = self.run_script('deploy.sh')
        self.assertEqual(result.returncode, 0, result.stderr)
        calls = self.calls()
        self.assertEqual(calls.count('ssh '), 2)
        self.assertEqual(calls.count('scp '), 1)
        self.assertIn('StrictHostKeyChecking=yes', calls)
        self.assertIn('compose.backend.yml', calls)
        self.assertIn('deploy-remote.sh', calls)
        self.assertIn('ssh-stdin-ok', calls)
        self.assertNotIn(self.env['CI_JOB_TOKEN'], calls + result.stdout + result.stderr)
        self.assertLess(calls.index('mkdir'), calls.index('scp '))
        self.assertLess(calls.index('scp '), calls.index('bash '))
        key_argument = calls.split(' -i ', 1)[1].split(' -p ', 1)[0]
        check = subprocess.run([BASH, '-c', 'test ! -e "$1"', '--', key_argument], env=self.env)
        self.assertEqual(check.returncode, 0)

    def test_wrapper_stops_after_transfer_failure_and_cleans_credentials(self):
        self.env['TEST_SCP_EXIT'] = '7'
        result = self.run_script('deploy.sh')
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.calls().count('ssh '), 1)
        self.assertNotIn('ssh-stdin-ok', self.calls())
        key_argument = self.calls().split(' -i ', 1)[1].split(' -p ', 1)[0]
        check = subprocess.run([BASH, '-c', 'test ! -e "$1"', '--', key_argument], env=self.env)
        self.assertEqual(check.returncode, 0)

    def prepare_remote(self):
        self.release = self.root / 'deployment' / 'releases' / ('a' * 40)
        self.release.mkdir(parents=True)
        self.server_env = self.root / 'server.env'
        self.server_env.write_text('private=synthetic\n')
        self.server_env.chmod(0o600)
        shutil.copyfile(ROOT / '.ci' / 'compose.backend.yml', self.release / 'compose.backend.yml')
        self.fake('stat', 'printf "%s\\n" "${TEST_ENV_MODE:-600}"\n')
        self.fake('docker', '''printf 'docker %s\\n' "$*" >> "$TEST_LOG"
printf 'config %s\\n' "$DOCKER_CONFIG" >> "$TEST_LOG"
if [[ "$1" == login ]]; then IFS= read -r token; test "$token" = "$TEST_TOKEN"; printf 'login-stdin-ok\\n' >> "$TEST_LOG"; fi
if [[ "${TEST_FAIL_STAGE:-}" == login && "$1" == login ]]; then exit 11; fi
if [[ "${TEST_FAIL_STAGE:-}" == config && "$*" == *" config --quiet" ]]; then exit 12; fi
if [[ "${TEST_FAIL_STAGE:-}" == pull && "$*" == *" pull backend" ]]; then exit 13; fi
if [[ "$*" == *" up "* && "${TEST_UP_FAIL:-0}" == 1 ]]; then exit 9; fi
''')
        return [shell_path(self.release), shell_path(self.server_env), 'registry.example.com', 'gitlab-ci-token', 'registry.example.com/team/project/backend:' + 'a' * 40, '18080', 'staging']

    def test_remote_order_credentials_cleanup_and_release_state(self):
        args = self.prepare_remote()
        result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
        self.assertEqual(result.returncode, 0, result.stderr)
        calls = self.calls()
        for expected in ('login-stdin-ok', 'config --quiet', 'pull backend', 'up -d --no-build --no-deps backend', '--project-name cacc-api-staging'):
            self.assertIn(expected, calls)
        self.assertLess(calls.index('login '), calls.index('config --quiet'))
        self.assertLess(calls.index('config --quiet'), calls.index('pull backend'))
        self.assertLess(calls.index('pull backend'), calls.index('up -d'))
        self.assertNotIn('synthetic-ci-token', calls + result.stdout + result.stderr)
        self.assertNotIn('frontend', calls)
        self.assertNotIn('migration', calls.lower())
        current = self.release.parents[1] / 'current-image'
        self.assertEqual(current.read_text().strip(), args[4])
        for line in calls.splitlines():
            if line.startswith('config '):
                check = subprocess.run([BASH, '-c', 'test ! -e "$1"', '--', line[7:]], env=self.env)
                self.assertEqual(check.returncode, 0)

    def test_remote_up_failure_preserves_current_release(self):
        args = self.prepare_remote()
        current = self.release.parents[1] / 'current-image'
        current.write_text('previous-image\n', newline='\n')
        self.env['TEST_UP_FAIL'] = '1'
        result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(current.read_text(), 'previous-image\n')
        for line in self.calls().splitlines():
            if line.startswith('config '):
                check = subprocess.run([BASH, '-c', 'test ! -e "$1"', '--', line[7:]], env=self.env)
                self.assertEqual(check.returncode, 0)

    def test_remote_rejects_public_env_file_before_docker(self):
        args = self.prepare_remote()
        self.env['TEST_ENV_MODE'] = '644'
        result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.calls(), '')

    def test_remote_records_previous_image_after_success(self):
        args = self.prepare_remote()
        current = self.release.parents[1] / 'current-image'
        previous = args[4].replace('a' * 40, 'b' * 40)
        current.write_text(previous + '\n', newline='\n')
        result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(current.read_text().strip(), args[4])
        self.assertEqual((current.parent / 'previous-image').read_text().strip(), previous)

    def test_remote_redeploy_same_sha_preserves_distinct_previous_image(self):
        args = self.prepare_remote()
        current = self.release.parents[1] / 'current-image'
        previous_file = current.parent / 'previous-image'
        current.write_text(args[4] + '\n', newline='\n')
        previous = args[4].replace('a' * 40, 'b' * 40)
        previous_file.write_text(previous + '\n', newline='\n')
        result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(previous_file.read_text().strip(), previous)

    def test_remote_login_config_pull_failures_stop_and_clean_credentials(self):
        args = self.prepare_remote()
        current = self.release.parents[1] / 'current-image'
        current.write_text('unchanged\n', newline='\n')
        for stage in ('login', 'config', 'pull'):
            with self.subTest(stage=stage):
                if self.log.exists():
                    self.log.unlink()
                self.env['TEST_FAIL_STAGE'] = stage
                result = self.run_script('deploy-remote.sh', args, 'synthetic-ci-token\n')
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(current.read_text(), 'unchanged\n')
                self.assertFalse((current.parent / 'previous-image').exists())
                calls = self.calls()
                self.assertNotIn('up -d', calls)
                if stage == 'login':
                    self.assertNotIn('config --quiet', calls)
                if stage == 'config':
                    self.assertNotIn('pull backend', calls)
                self.assertNotIn('synthetic-ci-token', calls + result.stdout + result.stderr)
                for line in calls.splitlines():
                    if line.startswith('config '):
                        check = subprocess.run([BASH, '-c', 'test ! -e "$1"', '--', line[7:]], env=self.env)
                        self.assertEqual(check.returncode, 0)

    def test_compose_contract_exposes_only_local_backend_and_enforces_security(self):
        compose = (ROOT / '.ci' / 'compose.backend.yml').read_text()
        self.assertEqual(re.findall(r'^  ([a-zA-Z0-9_-]+):$', compose, re.MULTILINE), ['backend'])
        self.assertNotRegex(compose, r'(?im)^\s*(build|privileged|network_mode):')
        self.assertIn('127.0.0.1:${BACKEND_PORT:', compose)
        self.assertIn('CACC_SERVER_ENV_FILE:', compose)
        for key, value in (('DatabaseMigrations__Enabled', 'false'), ('Seguridad__PermitirHttpSinTls', 'false'), ('ForwardedHeaders__Enabled', 'true')):
            self.assertIn(key + ': "' + value + '"', compose)
        self.assertIn('ASPNETCORE_ENVIRONMENT: Production', compose)
        self.assertIn('ASPNETCORE_URLS: "http://+:8080"', compose)
        self.assertNotRegex(compose, r'(?i)(skipauth|disableauth|anonymous)')


if __name__ == '__main__':
    unittest.main()
