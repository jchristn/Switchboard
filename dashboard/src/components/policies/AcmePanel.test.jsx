import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import AcmePanel from './AcmePanel';
import en from '../../i18n/locales/en/translation.json';

const base = {
  enabled: true,
  directoryUrl: 'https://acme.example/dir',
  hostNames: ['*.example.com', 'example.com'],
  certificate: { placeholder: false, issuer: 'CN=Test CA', notAfterUtc: '2027-03-01T00:00:00Z' },
  renewalDueUtc: '2027-01-20T00:00:00Z',
  renewals: 1,
  failures: 0,
};

function client(status) {
  return { getAcmeStatus: vi.fn(async () => status), renewAcmeCertificate: vi.fn(async () => status) };
}

describe('AcmePanel (7.4.0)', () => {
  it('shows the DNS-01 provider, the renewal reason, and the ARI window', async () => {
    const status = {
      ...base,
      challengeType: 'Dns01',
      dnsProvider: 'Cloudflare',
      useRenewalInfo: true,
      nextRenewalReason: 'RenewalInfo',
      renewalInfo: { supported: true, windowStartUtc: '2027-01-19T00:00:00Z', windowEndUtc: '2027-01-21T00:00:00Z', lastError: null },
    };
    render(<AcmePanel apiClient={client(status)} canRenew />);
    expect(await screen.findByText('DNS-01 through Cloudflare')).toBeInTheDocument();
    expect(screen.getByText(en.policies.acmePanel.stats.challengeType).closest('div')).toHaveAttribute('title', en.policies.acmePanel.stats.challengeTypeTip);
    expect(screen.getByText(en.policies.acmePanel.reasonRenewalInfo)).toBeInTheDocument();
    expect(screen.getByText(en.policies.acmePanel.stats.renewalWindow)).toBeInTheDocument();
    expect(screen.queryByText(/Renewal information could not be fetched/)).not.toBeInTheDocument();
  });

  it('shows HTTP-01, an immediate replacement, and a renewal information error', async () => {
    const status = {
      ...base,
      challengeType: 'Http01',
      nextRenewalReason: 'RenewalInfoImmediate',
      renewalInfo: { supported: true, lastError: 'service unavailable' },
    };
    render(<AcmePanel apiClient={client(status)} canRenew />);
    expect(await screen.findByText('HTTP-01')).toBeInTheDocument();
    expect(screen.getByText(en.policies.acmePanel.reasonRenewalInfoImmediate)).toBeInTheDocument();
    expect(screen.queryByText(en.policies.acmePanel.stats.renewalWindow)).not.toBeInTheDocument();
    expect(screen.getByText('Renewal information could not be fetched: service unavailable')).toHaveAttribute('title', en.policies.acmePanel.renewalInfoErrorTip);
  });

  it('leaves the 7.4 rows out for an older server', async () => {
    render(<AcmePanel apiClient={client(base)} canRenew />);
    expect(await screen.findByText('CN=Test CA')).toBeInTheDocument();
    expect(screen.queryByText(en.policies.acmePanel.stats.challengeType)).not.toBeInTheDocument();
    expect(screen.queryByText(en.policies.acmePanel.stats.renewalReason)).not.toBeInTheDocument();
  });
});
