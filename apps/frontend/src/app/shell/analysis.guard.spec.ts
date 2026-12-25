import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of } from 'rxjs';

import { StatusService } from '../data/status.service';
import { Status } from '../model/status';

import { ensureAnalysis } from './analysis.guard';

@Component({ standalone: true, template: '' })
class PageComponent {}

describe('ensureAnalysis', () => {
  it.each<[Status, string]>([
    [{ commits: 1, bugfixHotspots: true }, '/bugfix-hotspots'],
    [{ commits: 1, hiddenCoupling: true }, '/graph'],
    [{ commits: 1 }, '/graph'],
  ])('with the status %j, leads to %s', async (status, url) => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'graph', component: PageComponent },
          {
            path: 'bugfix-hotspots',
            canActivate: [ensureAnalysis('bugfixHotspots')],
            component: PageComponent,
          },
        ]),
        {
          provide: StatusService,
          useValue: { loadStatus: () => of(status) },
        },
      ],
    });
    const router = TestBed.inject(Router);

    await router.navigateByUrl('/bugfix-hotspots');

    expect(router.url).toBe(url);
  });
});
