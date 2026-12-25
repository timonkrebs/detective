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
  it.each<[Status, boolean]>([
    [{ commits: 1, hiddenCoupling: true }, true],
    [{ commits: 1 }, false],
  ])(
    'with the status %j, offers the hidden coupling: %s',
    (status, offered) => {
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

      const menu = fixture.nativeElement.querySelector('.menu').textContent;
      expect(menu).toContain('Change Coupling');
      expect(menu.includes('Hidden Coupling')).toBe(offered);
    }
  );
});
