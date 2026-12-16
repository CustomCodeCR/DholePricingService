#!/usr/bin/env python3
"""Verify master-triggered Pricing releases retain safety and FTL image guards."""
import re
from pathlib import Path
workflow = Path('.github/workflows/deploy-production.yml').read_text(encoding='utf-8')
trigger = workflow.split('\npermissions:', 1)[0]
assert re.search(r'(?m)^on:\s*$', trigger), 'Missing workflow trigger'
assert re.search(r'(?m)^  push:\s*\n    branches: \[master\]', trigger), 'Production must trigger on every master push'
assert not re.search(r'(?m)^    paths:', trigger), 'Production cannot filter out deployment commits'
assert 'confirm_production_deploy:' not in trigger, 'No manual confirmation input should be required'
assert "if: github.event_name == 'workflow_dispatch'" not in workflow, 'No job-level manual gate'
assert 'Verify production image FTL mapping before container replacement' in workflow
assert workflow.index('Verify production image FTL mapping before container replacement') < workflow.index('Deploy Pricing')
assert 'Validate configured Dynamics key against active template before redeploy' in workflow
assert 'Verify EF migrations are synchronized' in workflow
assert 'Verify Pricing API health' in workflow
assert 'cancel-in-progress: false' in workflow
assert 'Keep only master and develop branches' not in workflow
print('PASS: automatic master deployment with Dynamics/FTL/migration/health and rollback guards.')

# Deploy workflows are branch-exclusive; PRs use hosted Docker validation.
staging = Path('.github/workflows/deploy-staging.yml').read_text(encoding='utf-8')
ci = Path('.github/workflows/pricing-docker-pr.yml').read_text(encoding='utf-8')
for content, branch, group in ((staging, 'develop', 'staging'), (workflow, 'master', 'production')):
    trigger = content.split('\npermissions:', 1)[0]
    assert 'pull_request:' not in trigger, 'Deployment workflows must never run on PRs'
    assert f'group: dhole-pricing-{group}-deploy' in content
    assert 'cancel-in-progress: false' in content
    assert content.count(f"if: github.ref == 'refs/heads/{branch}' && github.event_name != 'pull_request'") == 2
    assert 'Export commit-specific Pricing images' in content
    assert 'sha256sum -c SHA256SUMS' in content
assert 'Acquire host deployment lease (shared)' in staging
assert 'Reports template smoke HTTP status' in staging
assert 'pull_request:' in ci and 'branches: [develop, master]' in ci
assert 'runs-on: ubuntu-latest' in ci and 'dhole-staging' not in ci
assert 'Verify EF migrations are synchronized' in ci
assert 'Dhole.Pricing.Api/Dockerfile' in ci and 'Dhole.Pricing.Workers/Dockerfile' in ci
assert 'upload-artifact' not in ci and 'docker save' not in ci
assert 'deploy:' not in ci and 'contents: write' not in ci
assert 'actions/checkout@v5' in staging and 'actions/upload-artifact@v6' in staging
assert 'actions/download-artifact@v7' in staging
print('PASS: isolated PR Docker CI, branch-only deploys, exact-image and smoke guards.')

for content in (staging, workflow):
    assert "REPORTS_COMPOSE_OVERRIDE" in content
    assert "validate_reports_mapping.py" in content
    assert content.index("Verify active Reports credentials before Pricing replacement") < content.index("up -d --no-deps --force-recreate --pull never pricing-workers")
    assert all('$REPORTS_COMPOSE_OVERRIDE' in line for line in content.splitlines() if 'docker compose --env-file' in line)
print("PASS: Reports credential mapping preflight occurs before Pricing replacement.")
