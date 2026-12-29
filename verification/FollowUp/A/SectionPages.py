"""Stored Emby home rows and independently paged extension cards in Test-Lists.py."""
import json
from urllib.parse import quote


def pages(server, users, call, request, own, public, state):
    check = server.check
    sample = 'FollowUpA/ListProbe'
    section = {}
    for owner in 'ab':
        home = 'Users/' + users[owner]['Id'] + '/HomeSections'
        name = 'A shared picks'
        call(home, owner, dict(Name=name, CustomName=name, SectionType='items', DisplayMode='mobile,desktop',
                               Query=dict(Recursive=True, IncludeItemTypes=['Video'], TagIds=[], Ids=[])))
        saved = call(home + '?displayMode=mobile,desktop', owner)
        selected = [s for s in saved if s.get('Name') == name and s.get('SectionType') == 'items']
        check('Stored items home row ' + owner, len(selected) == 1)
        section[owner] = selected[0]['Id']
        call(sample, body=dict(Section=section[owner], PublicId=public['VideoId'], PrivateId=own['VideoId']))

    def content(viewer, row, start, limit, claim=None):
        who = users[claim or viewer]['Id']
        path = 'Users/' + who + '/Sections/' + quote(row) + '/Items?StartIndex=' + str(start) + '&Limit=' + str(limit)
        status, raw = request(path, viewer)
        body = json.loads(raw) if status == 200 else {}
        expected = [i for i in range(start, min(156, start+limit)) if viewer == 'a' or i not in [4, 57, 120]]
        cards = body.get('Items', [])
        ids = [str(card['Id']) for card in cards]
        wanted = [public['VideoId'] if i == 0 else own['VideoId'] if i in [4, 57, 120] else str(-600000-i)
                  for i in expected]
        check(f'{viewer} offset {start} size {limit} verified cards and count',
              status == 200 and ids == wanted and body.get('TotalRecordCount') == len(expected)
              and (viewer == 'a' or b'A restricted' not in raw))
        return ids

    for n in range(4):
        for actor in 'ab':
            home = 'Users/' + users[actor]['Id'] + '/HomeSections?displayMode=mobile,desktop'
            saved = call(home, actor)
            check(f'Read saved row {n+1} ' + actor, section[actor] in [s['Id'] for s in saved])
            content(actor, section[actor], 0, 12)
            row = next(s for s in saved if s['Id'] == 'latestmedia_' + public['LibraryId'])
            route = 'Users/' + users[actor]['Id'] + '/Sections/' + row['Id'] + '/Items?Limit=12'
            result = call(route, actor)
            check(f'Native saved row {n+1} ' + actor, public['VideoId'] in [i['Id'] for i in result['Items']])
    for actor in 'ab':
        ids = [item for start in range(0, 201, 50) for item in content(actor, section[actor], start, 50)]
        check('All explicit pages ' + actor, len(ids) == (156 if actor == 'a' else 153))
    content('b', section['a'], 50, 50, 'a')
    content('b', section['b'], 57, 1)
    content('a', section['a'], 57, 1)
    for mobile in (False, True):
        for actor in 'ab':
            browser(server, call, state, actor, section[actor], mobile)


def browser(server, call, state, actor, section, mobile):
    from playwright.sync_api import sync_playwright
    origin = 'http://127.0.0.1:' + str(server.PORT)
    username = next(row['Name'] for row in state['Users'] if row['Owner'] == actor)
    with sync_playwright() as runner:
        edge = runner.chromium.launch(channel='msedge', headless=True,
            args=['--host-resolver-rules=MAP * ~NOTFOUND,EXCLUDE 127.0.0.1'])
        try:
            label = ('Mobile ' if mobile else 'Desktop ') + actor
            context = edge.new_context(viewport=dict(width=412, height=915) if mobile else dict(width=1360, height=850),
                                       is_mobile=mobile, has_touch=mobile)
            context.route('**/*', lambda route: route.continue_() if route.request.url.startswith(origin + '/') else route.abort())
            page = context.new_page()
            page.set_default_timeout(15000)
            page.goto(origin + '/web/index.html#!/home')
            page.get_by_text(username, exact=True).first.click()
            page.wait_for_url('**/index.html#!/home**')
            title = page.get_by_text('A shared picks', exact=True).first
            title.scroll_into_view_if_needed()
            title.wait_for()
            page.locator('.card:visible').filter(has_text='A sample 000').first.wait_for()
            call('FollowUpA/ListProbe', body={})
            title.click()
            page.wait_for_url('**sectionId=**')
            linked = section in page.url
            page.locator('.card:visible').filter(has_text='A sample 000').first.wait_for()
            restricted = page.locator('.card:visible').filter(has_text='A restricted').count()
            server.check('Web private card visibility ' + label, (restricted > 0) == (actor == 'a'))
            # Exercise the actual scrolling surface, including virtualized rows.
            cards = page.locator('.card:visible')
            seen = set()
            for _ in range(20):
                texts = cards.all_inner_texts()
                seen.update(line.strip() for text in texts for line in text.splitlines()
                            if line.strip().startswith('A sample ') or line.strip() == 'A restricted')
                if 'A sample 049' in seen:
                    break
                cards.last.scroll_into_view_if_needed(timeout=3000)
                page.wait_for_timeout(300)
            page.mouse.move(200, 420)
            for _ in range(3):
                page.mouse.wheel(0, 1800)
                page.wait_for_timeout(450)
            calls = call('FollowUpA/ListProbe', body={}).get('Pages', [])
            print('Web list', label, calls, len(seen), sorted(seen)[-1:], flush=True)
            server.check('Web opens real section ' + label, bool(calls and seen) and linked)
            server.check('Web reached end of verified page ' + label, 'A sample 049' in seen)
            server.check('Web never rendered denied card ' + label, actor == 'a' or 'A restricted' not in seen)
            server.ROWS.append(dict(Check='Emby Web See All ' + label, Passed=True,
                                    Fetches=calls, UniqueLabels=len(seen), RestrictedLabels=restricted))
        finally:
            edge.close()
