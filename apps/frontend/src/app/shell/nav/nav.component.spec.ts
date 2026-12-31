import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';

import { StatusService } from '../../data/status.service';
import { StatusStore } from '../../data/status.store';
import { Status } from '../../model/status';

import { NavComponent } from './nav.component';

describe('NavComponent', () => {
  function render(status: Status): HTMLElement {
    TestBed.configureTestingModule({
      imports: [NavComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        provideRouter([]),
        {
          provide: StatusService,
          useValue: { loadStatus: () => of(status) },
        },
      ],
    });
    const fixture = TestBed.createComponent(NavComponent);
    TestBed.inject(StatusStore).load();
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it.each<[Status, string[]]>([
    [{ commits: 1 }, []],
    [{ commits: 1, hiddenCoupling: true }, ['Hidden Coupling']],
    [{ commits: 1, bugfixHotspots: true }, ['Bugfix Hotspots']],
  ])(
    'with the status %j, offers these additional pages: %j',
    (status, offered) => {
      const menu = render(status).querySelector('.menu')?.textContent ?? '';

      expect(menu).toContain('Change Coupling');
      expect(menu.match(/Hidden Coupling|Bugfix Hotspots/g) ?? []).toEqual(
        offered
      );
    }
  );

  it.each<[Status, string | undefined]>([
    [{ commits: 1, note: 'This clone is shallow.' }, 'This clone is shallow.'],
    [{ commits: 1, note: null }, undefined],
    [{ commits: 1 }, undefined],
  ])('with the status %j, says on every page: %s', (status, note) => {
    expect(render(status).querySelector('.note')?.textContent).toBe(note);
  });
});
