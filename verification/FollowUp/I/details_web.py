"""Run against the disposable settings_server.py fixture with the Personal YouTube enabled."""
import sys
from playwright.sync_api import sync_playwright
from settings_server import data, request, channel, PROFILE, JOB, wait, WORK


def read(path):
    return request(path, actor=actor)


shared = '--shared' in sys.argv
actor = 'bob' if shared else 'alice'
user = data[actor]['id']
profile = read(PROFILE)
if not shared and profile['Channels'] != [channel(87)]:
    request(PROFILE, dict(ExpectedRevision=profile['Revision'], Channels=[channel(87)]), 'alice')
if not shared:
    wait(lambda: read(JOB)['State'] == 'Ready')
root = next(x['Id'] for x in read('Channels?UserId=' + user)['Items'] if x['Name'] == 'YouTube')


def children(parent):
    return read('Users/' + user + '/Items?ParentId=' + parent)['Items']


author = 'Kanal 88' if shared else 'Kanal 87'
folder = next(i for i in children(root) if i['Name'] == author)
videos = children(folder['Id'])
vid = videos[0]['Id']
path = 'YouTubePlugin/Details/' + vid
details = read(path)
assert details['Parent'] == folder['Id'] and details['Subscribers'] == 12900
if not shared:
    assert request(path, actor='bob', status=404) == 404
    playback = dict(ItemId=vid, PlayMethod='DirectPlay', PositionTicks=0, PlaySessionId='123456789abcdef0123456789abcdef0')
    for action in ['Playing', 'Playing/Stopped']:
        request('Sessions/'+action, playback, actor, status=(200,204))
    assert read('Users/'+user+'/Items/'+vid)['UserData']['LastPlayedDate']
assert request(path, actor='blocked', status=404) == 404


def inspect(browser, mobile):
    page = browser.new_page(viewport={'width':390, 'height':844} if mobile else {'width':1366, 'height':870},
                            is_mobile=mobile, has_touch=mobile, locale='en-US')
    page.set_default_timeout(10000)
    errors = []
    images = []
    page.on('pageerror', lambda err: errors.append(err.name))
    web = data['base'] + '/web/index.html#!/'
    def local(route):
        url = route.request.url
        if "/Images/" in url:
            images.append(url)
        if url.startswith(('https://yt3.ggpht.com/test-', 'https://i.ytimg.com/vi/walkthro')) or (
                url.startswith(data['base'] + '/') and '/Images/' in url and any(i['Id'] in url for i in videos + [folder])):
            return route.fulfill(content_type='image/svg+xml', body='<svg xmlns="http://www.w3.org/2000/svg" width="960" height="540"><rect width="960" height="540" fill="#29715b"/><circle cx="380" cy="290" r="170" fill="#adc8dd"/></svg>')
        return route.continue_() if url.startswith(data['base'] + '/') else route.abort()
    page.route('**/*', local)
    page.goto(web + 'startup/manuallogin.html?serverId=' + data['id'])
    field = page.locator('form input[type=text]:visible').first
    field.fill(actor)
    field.locator('xpath=ancestor::form').locator('button[type=submit]').click()
    page.wait_for_function("() => window.ApiClient && ApiClient.getCurrentUserId() && !location.hash.includes('login')")
    page.goto(web + 'item?id=' + vid + '&serverId=' + data['id'])
    page.locator('.extrasItemsContainer').first.get_by_text(videos[1]['Name'], exact=True).first.wait_for()
    page.wait_for_timeout(350)
    page.screenshot(path=WORK / (actor + ('-mobile.png' if mobile else '-desktop.png')))
    assert page.locator('[data-yt-detail=author]').first.inner_text() == author
    assert '12,900' in page.locator('[data-yt-detail=about]').first.inner_text()
    assert '2,968' in page.locator('.itemView .tagline').first.inner_text()
    assert '2,968' not in page.locator('.itemView .overview-text').first.inner_text()
    assert author in page.locator('.extrasSection h2').first.inner_text()
    row = page.locator('.extrasItemsContainer').first
    assert videos[1]['Name'] in row.inner_text() and videos[0]['Name'] not in row.inner_text()
    if shared and not mobile:
        assert page.locator('[data-yt-detail=backdrop]').count() == 1
        assert page.locator('.detailImageContainer-main img').first.evaluate("img => img.currentSrc.includes('maxres')")
    if not shared:
        assert page.locator('.itemView .dateLastPlayedText').first.inner_text()
        assert any('detail-' + vid in url for url in images)
        assert not any('detail-' + videos[1]['Id'] in url for url in images)
        if not mobile:
            assert any(vid + '/Images/Backdrop' in url for url in images)
    assert page.locator('.itemView .linksSection a').count() == 2
    if not mobile:
        row.get_by_text(videos[1]['Name'], exact=True).first.click()
        page.wait_for_function("id => location.hash.includes('id=' + id)", arg=videos[1]['Id'])
        page.locator('.itemView:visible [data-yt-detail=author]').first.wait_for()
    assert not errors
    print('PASS', actor, 'mobile' if mobile else 'desktop', flush=True)
    page.close()


with sync_playwright() as runner:
    browser = runner.chromium.launch(channel='msedge', headless=True)
    try:
        inspect(browser, False)
        inspect(browser, True)
    finally:
        browser.close()
