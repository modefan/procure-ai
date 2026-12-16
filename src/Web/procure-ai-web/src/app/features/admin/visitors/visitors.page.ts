import { DatePipe } from '@angular/common';
import { Component, computed, inject, OnInit } from '@angular/core';
import { VisitDto } from '../../../api/access/models/visit-dto';
import { Ranking } from './ranking';
import { PERIODS, VisitorColumn, VisitorsStore } from './visitors.store';

const ROLE_LABELS: Record<string, string> = {
  tom: 'Requester',
  maria: 'Manager',
  dept: 'Department head',
  thandi: 'Finance',
  admin: 'Admin',
  ben: 'Globex manager',
};

const roleLabel = (key: string): string => ROLE_LABELS[key] ?? key;

/** Who visits the site (the owner only, see `siteOwnerGuard`): how many people, from where, how they found it and what they tried. */
@Component({
  selector: 'app-visitors-page',
  imports: [DatePipe, Ranking],
  template: `
    <section class="mx-auto max-w-6xl px-4 py-8">
      <div class="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 class="text-2xl font-bold tracking-tight text-slate-900">Visitors</h1>
          <p class="mt-1 text-slate-600">People who used the site. Bots and your own browsers are left out. Only you can see this page.</p>
        </div>
        <div class="segmented" role="group" aria-label="Period">
          @for (period of periods; track period.days) {
            <button type="button" [attr.aria-pressed]="store.days() === period.days" (click)="store.load(period.days)">{{ period.label }}</button>
          }
        </div>
      </div>

      @if (store.error(); as message) {
        <div role="alert" class="mt-6 flex flex-wrap items-center justify-between gap-3 rounded-lg border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-900">
          <span>{{ message }}</span>
          <button type="button" class="btn-secondary" (click)="store.load()">Try again</button>
        </div>
      }

      @if (store.report(); as report) {
        <div [attr.aria-busy]="store.isLoading()">
          <dl class="mt-6 grid gap-4 sm:grid-cols-3">
            <div class="card" data-testid="visitors">
              <dt class="text-sm text-slate-600">Visitors</dt>
              <dd class="mt-1 text-3xl font-bold text-slate-900">{{ report.visitors }}</dd>
            </div>
            <div class="card" data-testid="tried-demo">
              <dt class="text-sm text-slate-600">Signed in to the demo</dt>
              <dd class="mt-1 text-3xl font-bold text-slate-900">{{ report.triedDemo }}</dd>
            </div>
            <div class="card" data-testid="bots">
              <dt class="text-sm text-slate-600">Likely bots, not counted</dt>
              <dd class="mt-1 text-3xl font-bold text-slate-900">{{ report.likelyBots }}</dd>
            </div>
          </dl>

          <figure class="card mt-4" data-testid="chart">
            <figcaption class="flex items-baseline justify-between gap-3">
              <span class="text-sm font-semibold text-slate-900">{{ store.weekly() ? 'Daily visitors, added up per week' : 'Visitors per day' }}</span>
              <span class="text-xs text-slate-500">Most: {{ highest() }}</span>
            </figcaption>
            <div class="visit-columns mt-4" aria-hidden="true">
              @for (column of columns(); track column.from) {
                <div class="visit-slot">
                  <span class="visit-column" [style.--progress]="column.height"></span>
                  <span class="visit-tip">{{ column.from | date: 'd MMM' }}@if (column.to !== column.from) { – {{ column.to | date: 'd MMM' }}}: <b>{{ column.visitors }}</b></span>
                </div>
              }
            </div>
            <div class="mt-2 flex justify-between text-xs text-slate-500" aria-hidden="true">
              <span>{{ report.from | date: 'd MMM y' }}</span><span>{{ report.to | date: 'd MMM y' }}</span>
            </div>
            <!-- On a wrapper: a table ignores the 1 px height of sr-only and would stretch the page. -->
            <div class="sr-only">
              <table>
                <caption>{{ store.weekly() ? 'Visitors per week' : 'Visitors per day' }}</caption>
                <thead><tr><th scope="col">From</th><th scope="col">Visitors</th></tr></thead>
                <tbody>
                  @for (column of columns(); track column.from) {
                    <tr><td>{{ column.from | date: 'd MMM y' }}</td><td>{{ column.visitors }}</td></tr>
                  }
                </tbody>
              </table>
            </div>
          </figure>

          <div class="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <app-ranking heading="Countries" [rows]="report.countries" />
            <app-ranking heading="Cities" [rows]="report.cities" />
            <app-ranking heading="Came from" [rows]="report.referrers" unknown="Opened directly" />
            <app-ranking heading="Demo roles tried" [rows]="roles()" />
          </div>

          <h2 class="mt-8 text-lg font-semibold text-slate-900">Latest visits</h2>
          <ul class="mt-3 divide-y divide-slate-100 rounded-xl border border-slate-200 bg-white shadow-sm" data-testid="latest">
            @for (visit of report.latest; track $index) {
              <li class="grid gap-x-4 gap-y-1 px-4 py-3 text-sm sm:grid-cols-2 lg:grid-cols-[9rem_minmax(0,1.3fr)_minmax(0,1fr)_minmax(0,1fr)]">
                <time class="whitespace-nowrap text-slate-600 tabular-nums" [attr.datetime]="visit.lastSeen">{{ visit.lastSeen | date: 'd MMM y, HH:mm' }}</time>
                <span class="min-w-0">
                  <span class="block truncate font-medium text-slate-900" [title]="place(visit)">{{ place(visit) }}</span>
                  @if (visit.network) {
                    <span class="block truncate text-xs text-slate-500" [title]="visit.network">{{ visit.network }}</span>
                  }
                </span>
                <span class="min-w-0">
                  <span class="block truncate text-slate-700" [title]="visit.referrer">{{ visit.referrer ? 'From ' + visit.referrer : 'Opened directly' }}</span>
                  <span class="block truncate text-xs text-slate-500">{{ visit.device }}, {{ visit.browser }}</span>
                </span>
                <span class="min-w-0 text-slate-700">{{ tried(visit) }}</span>
              </li>
            } @empty {
              <li class="px-4 py-8 text-center text-sm text-slate-600">No visitors in this period.</li>
            }
          </ul>
          <p class="mt-3 text-xs text-slate-500">
            Someone who comes back in the same month counts once. Places are estimates from the internet address, which is not stored; cities are often wrong.
            <a href="https://db-ip.com" target="_blank" rel="noopener noreferrer" class="text-indigo-700 underline">IP geolocation by DB-IP</a>.
          </p>
        </div>
      } @else if (!store.error()) {
        <div class="card mt-6 space-y-4" role="status" aria-live="polite">
          <span class="sr-only">Loading the visitors</span>
          <div class="h-8 animate-pulse rounded bg-slate-200" aria-hidden="true"></div>
          <div class="h-32 animate-pulse rounded bg-slate-200" aria-hidden="true"></div>
        </div>
      }
    </section>
  `,
})
export class VisitorsPage implements OnInit {
  protected readonly store = inject(VisitorsStore);
  protected readonly periods = PERIODS;

  protected readonly highest = computed(() => Math.max(0, ...this.store.columns().map((c) => c.visitors)));
  protected readonly columns = computed<(VisitorColumn & { height: string })[]>(() =>
    this.store.columns().map((c) => ({ ...c, height: `${(c.visitors / Math.max(1, this.highest())) * 100}%` })),
  );
  protected readonly roles = computed(() => (this.store.report()?.demoRoles ?? []).map((r) => ({ ...r, name: roleLabel(r.name) })));

  ngOnInit(): void {
    void this.store.load();
  }

  protected place(visit: VisitDto): string {
    return [visit.city, visit.country].filter(Boolean).join(', ') || 'Unknown place';
  }

  protected tried(visit: VisitDto): string {
    return visit.demoRoles.length > 0 ? `Tried: ${visit.demoRoles.map(roleLabel).join(', ')}` : 'Looked only';
  }
}
