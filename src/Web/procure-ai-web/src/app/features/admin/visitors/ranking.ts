import { Component, computed, input } from '@angular/core';
import { VisitorCountDto } from '../../../api/access/models/visitor-count-dto';

const SHOWN = 8;

/** A ranked list with a bar per row (the longest is the first). */
@Component({
  selector: 'app-ranking',
  template: `
    <h2 class="text-sm font-semibold text-slate-900">{{ heading() }}</h2>
    <ol class="mt-3 space-y-3">
      @for (row of shown(); track row.name) {
        <li>
          <div class="flex items-baseline justify-between gap-3 text-sm">
            <span class="min-w-0 truncate text-slate-700" [title]="row.name || unknown()">{{ row.name || unknown() }}</span>
            <span class="font-medium text-slate-900 tabular-nums">{{ row.visitors }}</span>
          </div>
          <div class="rank-track" aria-hidden="true"><span class="rank-fill" [style.--progress]="row.share"></span></div>
        </li>
      } @empty {
        <li class="text-sm text-slate-500">Nothing yet.</li>
      }
    </ol>
    @if (more(); as count) {
      <p class="mt-3 text-xs text-slate-500">and {{ count }} more</p>
    }
  `,
  host: { class: 'card block min-w-0' },
})
export class Ranking {
  readonly heading = input.required<string>();
  readonly rows = input.required<VisitorCountDto[]>();
  /** What a row without a name is called. */
  readonly unknown = input('Unknown');

  protected readonly shown = computed(() => {
    const top = Math.max(1, ...this.rows().map((r) => r.visitors));
    return this.rows().slice(0, SHOWN).map((r) => ({ ...r, share: `${(r.visitors / top) * 100}%` }));
  });
  protected readonly more = computed(() => Math.max(0, this.rows().length - SHOWN));
}
