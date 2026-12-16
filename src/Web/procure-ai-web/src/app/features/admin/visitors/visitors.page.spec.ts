import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { VisitorReportDto } from '../../../api/access/models/visitor-report-dto';
import { VisitorsService } from '../../../api/access/services/visitors.service';
import { siteOwnerGuard } from '../../../core/auth/site-owner.guard';
import { APP_ROUTES } from '../../app.routes';
import { VisitorsPage } from './visitors.page';
import { southAfricanDay, VisitorsStore } from './visitors.store';

const dayList = (count: number) =>
  Array.from({ length: count }, (_, i) => ({ day: southAfricanDay(Date.parse('2026-12-16T10:00:00Z'), count - 1 - i), visitors: i === count - 1 ? 3 : 1 }));

const report = (change: Partial<VisitorReportDto> = {}): VisitorReportDto => ({
  from: '2026-11-17', to: '2026-12-16', visitors: 12, triedDemo: 5, likelyBots: 40, days: dayList(30),
  countries: [{ name: 'South Africa', visitors: 8 }, { name: '', visitors: 4 }],
  cities: [{ name: 'Cape Town, South Africa', visitors: 8 }],
  referrers: [{ name: '', visitors: 9 }, { name: 'github.com', visitors: 3 }],
  demoRoles: [{ name: 'tom', visitors: 5 }],
  latest: [{
    firstSeen: '2026-12-16T08:00:00Z', lastSeen: '2026-12-16T08:05:00Z', pageLoads: 2, country: 'India', city: 'Gurugram', network: 'Fusionnet',
    referrer: 'github.com', device: 'Computer', browser: 'Chrome', landingPage: '/', demoRoles: ['tom', 'admin'],
  }],
  ...change,
});

describe('VisitorsPage', () => {
  const text = (el: Element | null) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

  async function setup(getVisitors = vi.fn().mockResolvedValue(report())) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: VisitorsService, useValue: { getVisitors } }] });
    const fixture = TestBed.createComponent(VisitorsPage);
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, getVisitors };
  }

  it('shows how many people came, from where and what they tried', async () => {
    const { el } = await setup();
    expect(text(el.querySelector('[data-testid="visitors"]'))).toBe('Visitors12');
    expect(text(el.querySelector('[data-testid="tried-demo"]'))).toContain('5');
    expect(text(el.querySelector('[data-testid="bots"]'))).toContain('40');
    const rankings = [...el.querySelectorAll('app-ranking')].map(text);
    expect(rankings[0]).toBe('CountriesSouth Africa8Unknown4');
    expect(rankings[2]).toContain('Opened directly9');
    expect(rankings[3]).toContain('Requester5');
    const latest = text(el.querySelector('[data-testid="latest"]'));
    expect(latest).toContain('Gurugram, India');
    expect(latest).toContain('Tried: Requester, Admin');
  });

  it('asks for the chosen period and shows weeks for a long one', async () => {
    const { fixture, el, getVisitors } = await setup();
    const today = southAfricanDay(Date.now());
    expect(getVisitors).toHaveBeenLastCalledWith({ from: southAfricanDay(Date.now(), 29), to: today });
    expect(el.querySelectorAll('.visit-column').length).toBe(30);

    getVisitors.mockResolvedValue(report({ days: dayList(90) }));
    [...el.querySelectorAll('button')].find((b) => text(b) === '90 days')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(getVisitors).toHaveBeenLastCalledWith({ from: southAfricanDay(Date.now(), 89), to: today });
    const columns = TestBed.inject(VisitorsStore).columns();
    expect(columns.length).toBe(13);
    expect(columns.at(-1)).toEqual({ from: '2026-12-10', to: '2026-12-16', visitors: 9 });
    expect(columns.reduce((sum, c) => sum + c.visitors, 0)).toBe(92);
  });

  it('says so when there were no visitors, and when it cannot load', async () => {
    const { el } = await setup(vi.fn().mockResolvedValue(report({ visitors: 0, latest: [], countries: [] })));
    expect(text(el.querySelector('[data-testid="latest"]'))).toBe('No visitors in this period.');
    TestBed.resetTestingModule();
    const failed = await setup(vi.fn().mockRejectedValue(new Error('down')));
    expect(text(failed.el.querySelector('[role="alert"]'))).toContain('could not be loaded');
  });

  it('is for the site owner only', () => {
    expect(APP_ROUTES.find((r) => r.path === 'admin/visitors')?.canActivate ?? APP_ROUTES.flatMap((r) => r.children ?? []).find((r) => r.path === 'admin/visitors')?.canActivate)
      .toEqual([siteOwnerGuard]);
  });
});
