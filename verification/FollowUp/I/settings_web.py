"""Playwright regression on the private settings_server fixture. No external browsing."""
from playwright.sync_api import sync_playwright, expect
import re
import sys
import time
from concurrent.futures import ThreadPoolExecutor
from settings_server import (CONFIG, ID, JOB, PROFILE, SEARCH, STATUS, WORK, channel, data, docker,
                             lookup, mock, name, request, restart, wait)


def open_view(browser, who, mobile=False, dark=False):
    width, height = (390,844) if mobile else (1366,768)
    page = browser.new_page(viewport={'width':width,'height':height}, has_touch=mobile, is_mobile=mobile,
                            color_scheme='dark' if dark else 'light', locale='en-US')
    page.set_default_timeout(8500)
    page.on('pageerror',lambda err: print('pageerror',err.name,flush=True))
    def local(route):
        if route.request.url.startswith(data['base']+'/'):
            return route.continue_()
        if route.request.url.startswith('https://yt3.ggpht.com/test-'):
            return route.fulfill(content_type='image/svg+xml',body='<svg xmlns="http://www.w3.org/2000/svg" width="80" height="80"><circle cx="40" cy="40" r="40" fill="#286451"/></svg>')
        return route.abort()
    page.route('**/*',local)
    web = data['base'] + '/web/index.html#!/'
    page.goto(web + 'startup/manuallogin.html?serverId=' + data['id'])
    field = page.locator('form input[type=text]:visible').first
    field.fill(who)
    form = field.locator('xpath=ancestor::form')
    if who == 'admin':
        form.locator('input[type=password]').fill(data['pw'])
    form.locator('button[type=submit]').click()
    page.wait_for_function("() => window.ApiClient && ApiClient.getCurrentUserId() && !location.hash.includes('login')")
    admin = who == 'admin'
    page.goto(web+'configurationpage?name=YouTube'+('Configuration' if admin else 'PersonalSettings'))
    page.locator('#youtubeConfigurationRoot' if admin else '.ytPersonalForm').wait_for()
    page.wait_for_timeout(500)
    # Emby uses its own theme, independently of prefers-color-scheme.
    page.evaluate("""async dark => {
        const old = dark ? 'light' : 'dark', theme = dark ? 'dark' : 'light';
        document.documentElement.classList.replace('theme-' + old, 'theme-' + theme);
        await Promise.all([...document.querySelectorAll('link[rel=stylesheet]')]
            .filter(l => l.href.includes('/themes/' + old + '/')).map(link => new Promise((ok, fail) => {
                link.onload = ok; link.onerror = fail;
                link.href = link.href.replace('/themes/' + old + '/', '/themes/' + theme + '/');
            })));
    }""",dark)
    return page



def inside(target):
    return target.evaluate("""el => {
        const r=el.getBoundingClientRect();
        return r.left>=0 && r.top>=0 && r.right<=innerWidth && r.bottom<=innerHeight &&
          el.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2));
    }""")


def config():
    return request(f'Plugins/{ID}/Configuration')


def first(browser, mobile, dark):
    request(CONFIG,dict(ApiKey='',PersonalYouTubeEnabled=False,ShowTrending=False,ShowCategories=False))
    assert lookup('blocked-before-start')['ErrorCode']=='Disabled'
    p = open_view(browser,'admin',mobile,dark)
    el = p.locator
    assert inside(el('#txtApiKey')) and inside(el('#guideToggle'))
    el('#guideToggle').click()
    expect(el('#setupGuidePage')).to_be_visible()
    el('#backToSettings').click()
    el('#txtApiKey').fill('unfinished')
    expect(el('#chkShowShorts')).to_have_count(0)
    el('#chkShowLikeCount + span').click()
    expect(el('#saveStatus')).to_have_text('Saved')
    assert not config()['ApiKey']
    el('#cancelKey').click()
    expect(el('#txtApiKey')).to_have_value('')
    el('#txtApiKey').fill('server-test')
    p.route('**/YouTubePlugin/SaveConfiguration*',lambda r:r.fulfill(status=503,body='offline'),times=1)
    el('#saveKey').click()
    expect(el('#keyMessage')).to_contain_text('Could not save')
    expect(el('#quotaSummary')).to_be_hidden()
    el('#saveKey').click()
    expect(el('#quotaSummary')).to_be_visible()
    el('#quotaPolicy > summary').click()
    expect(el('#quotaSummary')).to_be_hidden()
    expect(el('#usageMeters')).to_be_visible()
    el('#quotaPolicy > summary').click()
    expect(el('#quotaSummary')).to_be_visible()
    expect(el('#usageMeters')).to_be_hidden()
    el('#changeKey').click()
    el('#txtApiKey').fill('ignore-change')
    el('#cancelKey').click()
    assert config()['ApiKey']=='server-test'
    expect(el('#serverSettings #chkPersonalYouTubeEnabled + span')).to_be_visible()
    el('#chkPersonalYouTubeEnabled + span').click()
    expect(el('#saveStatus')).to_have_text('Saved')
    expect(el('#personalSummary')).to_contain_text('Restart Emby')
    el('#personalDiagnostics > summary').click()
    p.route('**/YouTubePlugin/PersonalServerStatus*',lambda r:r.fulfill(status=503,body='offline'),times=1)
    el('.ytPersonalServerReload').click()
    expect(el('#personalSummary')).to_contain_text('Status unavailable')
    el('#personalDiagnostics > summary').click()
    expect(el('#personalSummary')).to_be_visible()
    el('#personalDiagnostics > summary').click()
    el('.ytPersonalServerReload').click()
    expect(el('.ytPersonalServerStatus')).to_contain_text('Running server: Off')
    expect(el('#guideToggle')).to_have_text('Setup Guide')
    p.close()
    print('Initial key, rejected and retried save, restart pending, status unavailable and retry',mobile,dark, flush=True)


def admin(browser,mobile,dark):
    settings = dict(SavedItems='@old; PLdup, Music',WatchLaterPlaylist='PLdup',WatchLaterPollMinutes=9,
                  ShowTrending=True,ShowCategories=True,TrendingRegion='NO',TrendingCategory='10',MaxSearchVideos=34)
    request(CONFIG,settings)
    p = open_view(browser,'admin',mobile,dark)
    el = p.locator
    def toggle(name):
        el('#chk'+name+' + span').click()
    def saved():
        expect(el('#saveStatus')).to_have_text('Saved')
    def menu(item):
        row = el('.ytRow').filter(has=el('strong[data-item="'+item+'"]'))
        row.locator('button[aria-expanded]').click()
        return row
    def auto(item):
        menu(item).get_by_text('Automatically check',exact=False).click()
        saved()
    expect(el('#personalSummary')).to_have_text('On')
    expect(el('#diagnostics')).to_contain_text('Required controls: installed')
    assert request(STATUS)['DispatchVerified']
    assert el('#chkShowTrending + span').evaluate("e=>getComputedStyle(e,'::after').display!=='none'")
    assert inside(el('#btnAddSavedItem'))
    assert el('#savedItemsList .ytRow').count()==3
    expect(el('#savedItemsList')).to_contain_text('Auto-refresh')
    p.screenshot(path=WORK/f'admin-{mobile}-{dark}.png')
    for t,c in [(True,False),(False,False),(False,True),(True,True)]:
        toggle('ShowTrending' if t!=el('#chkShowTrending').is_checked() else 'ShowCategories')
        assert el('#regionRow').is_visible()==(t or c) and el('#categoryRow').is_visible()==t
        if not t and not c:
            toggle('ShowLikeCount')
            saved()
            snap = config()
            for k in ['SavedItems','WatchLaterPlaylist','WatchLaterPollMinutes','TrendingRegion','TrendingCategory']:
                assert snap[k]==settings[k],k
    saved()
    expect(el('#selectTrendingCategory')).to_have_value('10')
    expect(el('#selectTrendingRegion')).to_have_value('NO')
    auto('PLdup')
    assert config()['SavedItems']=='@old, PLdup, Music' and not config()['WatchLaterPlaylist']
    auto('PLdup')
    assert config()['SavedItems']=='@old, Music' and config()['WatchLaterPlaylist']=='PLdup'
    entry=el('#txtSavedItemEntry')
    entry.fill('https://www.youtube.com/@new,https://youtube.com/channel/'+channel(7)+';Mix\nhttps://youtube.com/watch?v=abcd&list=PLtest,https://example.org/bad;WL;UCbad')
    el('#autoPlaylist + span').click()
    entry.press('Enter')
    expect(el('#entryError')).to_contain_text('Private Watch Later')
    assert entry.input_value()=='https://example.org/bad\nWL\nUCbad'
    saved()
    assert config()['WatchLaterPlaylist']=='PLdup, PLtest'
    entry.fill('https://youtube.com/playlist?list=UUtest;https://youtube.com/playlist?list=OLtest')
    el('#btnAddSavedItem').click()
    saved()
    menu('Mix').get_by_text('Edit',exact=True).click()
    el('input[aria-label="Edit Mix"]').fill('Forest')
    el('input[aria-label="Edit Mix"]').press('Enter')
    saved()
    menu('@old').get_by_text('Remove',exact=True).click()
    saved()
    assert config()['SavedItems']=='Music, @new, '+channel(7)+', Forest, UUtest, OLtest'
    p.route('**/YouTubePlugin/SaveConfiguration*',lambda r:r.fulfill(status=503,body='offline'),times=1)
    toggle('ShowCommentCount')
    expect(el('#retrySave')).to_be_visible()
    el('#retrySave').click()
    saved()
    el('#advanced > summary').click()
    el('#numMaxSearchVideos').fill('151')
    expect(el('#saveStatus')).to_contain_text('whole number')
    assert config()['MaxSearchVideos']==34
    el('#numMaxSearchVideos').fill('43')
    # Keep one response pending while two more fields change.
    if not mobile and not dark:
        def hold(route):
            response = route.fetch()
            time.sleep(.65)
            route.fulfill(response=response)
        p.route('**/YouTubePlugin/SaveConfiguration*',hold,times=1)
        p.wait_for_timeout(380)
    el('#numMaxChannelVideos').fill('35')
    el('#numWatchLaterPollMinutes').fill('8')
    saved()
    el('#selectChannelSortBy').select_option('rating')
    expect(el('#sortHelp')).to_be_visible()
    saved()
    p.reload()
    expect(el('#personalSummary')).to_have_text('On')
    expect(el('#savedItemsList .ytRow')).to_have_count(8)
    assert el('#txtApiKey').input_value()==''
    assert el('#selectTrendingCategory').input_value()=='10'
    assert [el('#num'+key).input_value() for key in ('MaxSearchVideos','MaxChannelVideos','WatchLaterPollMinutes')]==['43','35','8']
    assert el('#youtubeConfigurationRoot').evaluate("e=>e.scrollWidth<=e.clientWidth+1")
    p.close()
    print('Admin readback, lists, validation, queue, retry, visibility, restart confirmed',mobile,dark,flush=True)



def save_as(who, channels, **kw):
    rev = request(PROFILE,actor=who)['Revision']
    return request(PROFILE,dict(ExpectedRevision=rev,Channels=channels,**kw),who)


def fresh(who):
    rev = request(PROFILE,actor=who)['Revision']
    if rev:
        request(PROFILE+'/Delete',dict(ExpectedRevision=rev),who)
        wait(lambda:request(JOB,actor=who)['State']=='Deleted')


def personal(browser,mobile,dark):
    # Daily exhaustion is remembered by the running server for each key.
    request(CONFIG,dict(ApiKey=f'server-test-{mobile}-{dark}'))
    fresh('alice')
    p = open_view(browser,'alice',mobile,dark)
    el=p.locator
    q=el('#ytChannelQuery')
    expect(q).to_be_enabled()
    initial = request(PROFILE,actor='alice')
    assert initial.get('Quota') is None
    expect(el('.ytOAuth .ytRecommended')).to_be_visible()
    expect(el('.ytMethods .ytKey')).to_be_visible()
    expect(el('.ytKey')).not_to_have_attribute('open','')
    if request(JOB,actor='alice').get('ServerQuota'):
        expect(el('.ytQuotaTitle')).to_contain_text('serverkvoten')
    else:
        expect(el('.ytQuota')).to_be_hidden()
    calls = []
    p.on('request',lambda req:calls.append(1) if SEARCH in req.url else None)
    def search(text, count):
        q.fill(text)
        q.press('Enter')
        expect(el('.ytMatches .ytChannel')).to_have_count(count)
    def press(button):
        if mobile: button.tap()
        else: button.click()
    q.fill('   ')
    q.press('Enter')
    q.fill('friluftsliv')
    p.wait_for_timeout(250)
    assert not calls
    q.press('Enter')
    expect(el('.ytMatches .ytChannel')).to_have_count(5)
    assert len(calls)==1 and request(PROFILE,actor='alice')==initial
    assert el('.ytMatches .ytChannel').nth(0).locator('a').text_content()==el('.ytMatches .ytChannel').nth(1).locator('a').text_content()
    assert el('.ytMatches a').nth(1).get_attribute('href').endswith(channel(2))
    expect(el('.ytMatches img').first).to_be_visible()
    press(el('.ytMatches button').nth(1))
    expect(el('.ytMine')).to_contain_text('Ny')
    if mobile: assert inside(el('.ytPersonalSave'))
    p.screenshot(path=WORK/f'user-{mobile}-{dark}.png')
    press(el('.ytMore'))
    expect(el('.ytMatches .ytChannel')).to_have_count(6)
    press(el('.ytMatches button').first)
    for query in ('@tur2','https://youtube.com/@tur2','https://youtube.com/channel/'+channel(2),channel(2)):
        search(query,1)
        expect(el('.ytMatches button')).to_have_text('Lagt til')
    assert el('.ytMine .ytChannel').count()==2
    p.route('**/YouTubePlugin/MyProfile/ChannelSearch*',lambda r:r.fulfill(status=503,body='offline'),times=1)
    q.fill('network')
    q.press('Enter')
    expect(el('.ytSearchStatus')).to_contain_text('Kunne ikke hente kanaler')
    assert q.input_value()=='network' and el('.ytMine .ytChannel').count()==2
    search('@tur2',1)
    el('.ytClose').click()
    el('.ytMine button').first.click()
    expect(el('.ytMine button').first).to_have_text('Angre')
    el('.ytMine button').first.click()
    press(el('.ytPersonalSave'))
    expect(el('.ytPersonalStatus')).to_have_text('Innstillingene er lagret.')
    expect(el('.ytPersonalAvailability')).to_contain_text('2 videoer tilgjengelig',timeout=12000)
    expect(el('.ytQuotaTitle')).to_contain_text('serverkvoten')
    expect(el('.ytQuotaMeters')).to_be_visible()
    assert request(PROFILE,actor='alice')['Channels']==[channel(2),channel(1)]
    root = next(x for x in request('Channels',actor='alice')['Items'] if x['Name']=='YouTube')['Id']
    path='Users/'+data['alice']['id']+'/Items?ParentId='
    folders=request(path+root,actor='alice')['Items']
    foreign='Users/'+data['bob']['id']+'/Items?ParentId='
    public_ids={f['Id'] for f in request(foreign+root,actor='bob')['Items']}
    personal_folders=[f for f in folders if f['Name']=='Friluftsliv' and f['Id'] not in public_ids]
    assert len(personal_folders)==2
    assert {request(path+folder['Id'],actor='alice')['Items'][0]['Name'] for folder in personal_folders}=={'Turfilm 1','Turfilm 2'}
    p.reload()
    expect(el('.ytMine a').first).to_have_text('Friluftsliv')
    assert el('.ytMine a').first.get_attribute('href').endswith(channel(2))
    for query,message in [('empty','Fant ingen kanaler'),('https://youtu.be/video','Lim inn en lenke')]:
        q.fill(query)
        q.press('Enter')
        expect(el('.ytSearchStatus')).to_contain_text(message)
        assert q.input_value()==query
    before = len(calls)
    q.fill('slow')
    el('.ytSearch').evaluate('b=>{b.click();b.click()}')
    q.fill('@tur3')
    q.press('Enter')
    expect(el('.ytMatches a')).to_have_text('Kanal 3')
    assert len(calls)==before+2,len(calls)
    el('.ytMatches button').click()
    save_as('alice',[channel(1)])
    el('.ytPersonalSave').click()
    expect(el('.ytPersonalStatus')).to_contain_text('annen økt')
    expect(el('.ytPersonalSave')).to_be_disabled()
    assert el('.ytMine .ytChannel').count()==3
    p.once('dialog',lambda d:d.dismiss())
    el('.ytPersonalReload').click()
    assert el('.ytMine .ytChannel').count()==3
    p.once('dialog',lambda d:d.accept())
    el('.ytPersonalReload').click()
    expect(el('.ytMine .ytChannel')).to_have_count(1)
    expect(el('.ytMine a')).to_have_text('Friluftsliv')
    q.fill('slow')
    with p.expect_request('**/ChannelSearch*'):
        q.press('Enter')
    # Switch the active client identity mid-request. Then actually sign into Bob's profile.
    p.evaluate('id=>{ApiClient.getCurrentUserId=()=>id}',data['bob']['id'])
    expect(el('.ytPersonalStatus')).to_contain_text('Brukeren er endret')
    p.wait_for_timeout(1300)
    assert el('.ytMatches .ytChannel,.ytMine .ytChannel').count()==0
    assert not q.input_value() and not el('#ytPersonalApiKey').input_value()
    p.close()
    b=open_view(browser,'bob',mobile,dark)
    expect(b.locator('.ytMine a')).to_have_text('Kanal 4')
    assert not b.locator('.ytMatches').inner_text()
    b.locator('#ytChannelQuery').fill('quota')
    b.locator('#ytChannelQuery').press('Enter')
    expect(b.locator('.ytSearchStatus')).to_contain_text('Prøv et @brukernavn')
    b.close()
    print('Personal search, pagination, direct links, save, Emby videos, errors, conflict, user change',mobile,dark,flush=True)



def prepare():
    request(CONFIG,dict(ShowTrending=False,ShowCategories=False,SavedItems='',WatchLaterPlaylist='',ChannelSortBy='date'))
    save_as('bob',[channel(4)])
    wait(lambda:request(JOB,actor='bob')['State']=='Ready')


def server_checks():
    request(CONFIG,dict(ApiKey='server-test'))
    fresh('alice')
    actor='alice'
    profile=request(PROFILE,actor=actor)
    rev=profile['Revision']
    job=request(JOB,actor=actor)
    count=lambda:config()['QuotaSearchCallsToday']
    before=count()
    result=lookup('i-private-sample')
    assert len(result['Items'])==5 and result['NextPageToken']=='next'
    assert count()==before+1
    assert lookup('i-private-sample',PageToken='next')['Items'][0]['Id']==channel(6)
    assert request(PROFILE,actor=actor)==profile and request(JOB,actor=actor)==job
    log=lambda:docker('logs',mock).splitlines()
    n=len(log())
    request(SEARCH,dict(ExpectedRevision=rev, Query='abc'),'anonymous',status=(401,403))
    request('YouTubePlugin/SharedTitles',actor=actor,status=(401,403))
    assert lookup('abc','blocked')['ErrorCode']=='Disabled'
    for extra in [dict(UserId=data['bob']['id'],Query='abc'),dict(Query=''),dict(Query=' '*24),dict(Query='x'*17000),dict(Query='abc',PageToken='x'*2050),dict(Query='x',ResolveSaved=True)]:
        request(SEARCH,dict(ExpectedRevision=rev,**extra),actor,status=400)
    for bad in ['https://youtu.be/abcd','https://example.com/@tur2','https://www.youtube.com/watch?v=1','https://www.youtube.com/playlist?list=PLtest','https://www.youtube.com/channel/UCbad']:
        assert lookup(bad)['ErrorCode']=='InvalidChannelLink'
    assert not request(SEARCH+'?UserId='+data['bob']['id'],dict(ExpectedRevision=rev,ResolveSaved=True),actor)['Items']
    assert len(log())==n
    with ThreadPoolExecutor(2) as pool:
        delayed=pool.submit(lookup,'slow')
        wait(lambda:len(log())>n)
        assert lookup('abc')['ErrorCode']=='Busy'
        save_as(actor,[])
        assert lookup('@tur2','bob')['Items'][0]['Id']==channel(2)
        assert delayed.result()['ErrorCode']=='ProfileConflict'
    save_as(actor,[],ApiKey='bad-test')
    before=count()
    n=len(log())
    assert lookup('abc')['ErrorCode']=='PersonalKeyRejected'
    assert log()[n:]==['search personal'] and count()==before
    save_as(actor,[],ApiKey='personal-test')
    assert lookup('@tur2')['Items'][0]['Id']==channel(2) and len(lookup('ok')['Items'])==5 and count()==before
    usage = request(PROFILE,actor='alice')['Quota']
    assert usage['SearchCallsToday']==1 and usage['OtherUnitsToday']==1
    assert usage['SearchDailyLimit']==100 and usage['OtherDailyLimit']==10000
    assert not request(PROFILE,actor='bob').get('Quota')
    assert lookup('timeout')['ErrorCode']=='YouTubeUnavailable'
    fresh('alice')
    assert lookup('quota')['ErrorCode']=='DirectLookupAvailable'
    before=count()
    n=len(log())
    assert lookup('again','bob')['ErrorCode']=='SearchQuotaExceeded'
    assert len(log())==n and count()==before
    save_as(actor,[],ApiKey='full-test')
    assert lookup('quota')['ErrorCode']=='SearchQuotaExceeded'
    quota = request(PROFILE,actor=actor)['Quota']
    assert quota['SearchCallsToday']==1 and quota['OtherUnitsToday']==1
    assert lookup('again')['ErrorCode']=='SearchQuotaExceeded'
    assert request(PROFILE,actor=actor)['Quota']==quota
    fresh(actor)
    assert lookup('@tur2')['Items'][0]['Id']==channel(2)
    for f in ['/config/data/youtube-plugin.log','/config/logs/embyserver.txt']:
        content=docker('exec',name,'cat',f)
        assert 'i-private-sample' not in content and 'bad-test' not in content and 'personal-test' not in content
    print('Server owner, foreign, disabled, anonymous, forged inputs, revision, per-user concurrency, key isolation, quota, timeout, log checks',flush=True)


def profile_checks(browser):
    fresh('alice')
    request(CONFIG,dict(ApiKey=''))
    p=open_view(browser,'alice')
    el=p.locator
    expect(el('#ytChannelQuery')).to_be_disabled()
    expect(el('.ytOAuth .ytRecommended')).to_be_visible()
    el('.ytKey summary').click()
    expect(el('#ytPersonalApiKey')).to_be_visible()
    assert lookup('any')['ErrorCode']=='MissingKey'
    request(CONFIG,dict(ApiKey='bad-test'))
    assert lookup('abc')['ErrorCode']=='ServerKeyRejected'
    request(CONFIG,dict(ApiKey=''))
    expect(el('.ytQuota')).to_be_hidden()
    el('#ytPersonalApiKey').fill('bad-test')
    el('.ytSaveKey').click()
    expect(el('#ytChannelQuery')).to_be_enabled()
    request(CONFIG,dict(ApiKey='server-test'))
    el('#ytChannelQuery').fill('Tur')
    el('#ytChannelQuery').press('Enter')
    expect(el('.ytSearchStatus')).to_contain_text('personlige nøkkel')
    expect(el('.ytQuotaSearch')).to_have_text('Søk 1 / 100')
    el('#ytPersonalApiKey').fill('personal-test')
    el('.ytSaveKey').click()
    expect(el('.ytPersonalStatus')).to_have_text('Nøkkelen er lagret.')
    expect(el('.ytMethodName')).to_have_text('Personlig API-nøkkel')
    expect(el('.ytQuotaSearch')).to_have_text('Søk 0 / 100')
    el('#ytChannelQuery').press('Enter')
    expect(el('.ytMatches .ytChannel')).to_have_count(5)
    el('.ytMatches button').first.click()
    el('.ytPersonalSave').click()
    expect(el('.ytPersonalAvailability')).to_contain_text('1 video tilgjengelig',timeout=12000)
    expect(el('.ytQuotaSearch')).to_have_text('Søk 1 / 100')
    quota = request(PROFILE,actor='alice')['Quota']
    # channels.list, playlistItems.list and videos.list are separate requests.
    assert quota['OtherUnitsToday']==3 and request(JOB,actor='alice')['Quota']==quota
    bookmark = open_view(browser,'alice')
    expect(bookmark.locator('[data-title="YouTube"][data-controller*="YouTubePersonalSettings"]')).to_have_attribute(
        'data-controller', re.compile(r'^configurationpage\?name=YouTubePersonalSettings_[0-9a-f]{10}js$'))
    expect(bookmark.locator('.ytCount')).to_have_text('(1)')
    expect(bookmark.locator('#ytChannelQuery')).to_be_enabled()
    expect(bookmark.locator('.ytQuotaSearch')).to_have_text('Søk 1 / 100')
    bookmark.close()
    el('.ytClose').click()
    el('.ytMine button').last.click()
    el('.ytPersonalSave').click()
    expect(el('.ytMine .ytChannel')).to_have_count(0)
    assert request(PROFILE,actor='alice')['HasApiKey']
    el('.ytOptions summary').click()
    el('.ytPersonalDelete').click()
    expect(el('.ytConfirm')).to_contain_text('nøkkelen')
    el('.ytPersonalCancelDelete').click()
    assert request(PROFILE,actor='alice')['HasApiKey']
    el('.ytPersonalDelete').click()
    el('.ytPersonalDelete').click()
    expect(el('.ytPersonalStatus')).to_contain_text('slettet')
    assert not request(PROFILE,actor='alice')['HasApiKey']
    expect(el('.ytQuotaMeters')).to_be_hidden()
    expect(el('.ytQuotaDeferred')).to_contain_text('neste nullstilling')
    assert not request(PROFILE,actor='alice').get('Quota')
    # The server share is deferred until reset after deleting a personal key.
    save_as('alice',[channel(99),channel(2)],ApiKey='personal-test')
    wait(lambda:request(JOB,actor='alice')['State'] in ['Failed','Ready'])
    p.reload()
    expect(el('.ytMine a').first).to_have_text('Kanal utilgjengelig')
    expect(el('.ytMine a').last).to_have_text('Friluftsliv')
    el('.ytMine').get_by_text('Prøv igjen').click()
    expect(el('.ytMine a').first).to_have_text('Kanal utilgjengelig')
    el('#ytChannelQuery').fill('@tur3')
    el('#ytChannelQuery').press('Enter')
    el('.ytMatches button').click()
    el('.ytPersonalSave').click()
    expect(el('.ytPersonalStatus')).to_have_text('Innstillingene er lagret.')
    assert request(PROFILE,actor='alice')['Channels']==[channel(99),channel(2),channel(3)]
    # Stop the previous view's automatic lookup before measuring two batches.
    p.close()
    profile=save_as('alice',[channel(n) for n in range(10,110)],ApiKey='no-video-test')
    def failed():
        job = request(JOB,actor='alice')
        return job['ProfileRevision']==profile['Revision'] and job['State']=='Failed'
    wait(failed)
    n=docker('logs',mock).count('channels personal')
    result=request(SEARCH,dict(ExpectedRevision=profile['Revision'],ResolveSaved=True),'alice')
    assert len(result['Items'])==99 and docker('logs',mock).count('channels personal')==n+2
    p=open_view(browser,'alice')
    el=p.locator
    expect(el('.ytMine .ytChannel')).to_have_count(100)
    assert inside(el('.ytPersonalSave')) and inside(el('.ytKey summary'))
    el('#ytChannelQuery').fill('@tur2')
    el('#ytChannelQuery').press('Enter')
    el('.ytMatches button').click()
    expect(el('.ytMine .ytChannel')).to_have_count(101)
    el('.ytPersonalSave').click()
    expect(el('.ytPersonalStatus')).to_have_text('Innstillingene er lagret.')
    assert len(request(PROFILE,actor='alice')['Channels'])==101
    el('.ytMine').get_by_role('button',name='Fjern Kanal 109 @tur109').click()
    assert inside(el('.ytPersonalSave'))
    fresh('alice')
    p.close()
    print('Missing and rejected key, add key, retain last key, confirm delete, unavailable channel, 101 channels',flush=True)


def matrix():
    return [(m,d) for m in (False,True) for d in (False,True)]


if __name__ == '__main__':
    with sync_playwright() as pw:
        browser = pw.chromium.launch(channel='msedge',headless=True)
        print('Edge',browser.version,flush=True)
        for mode in sys.argv[1:]:
            if mode=='prepare':
                prepare()
                continue
            if mode=='extra':
                server_checks()
                profile_checks(browser)
                continue
            if mode=='restart':
                restart()
                wait(lambda:request(STATUS)['WorkerRunning'])
                continue
            for mobile,dark in matrix():
                {'first':first,'admin':admin,'personal':personal}[mode](browser,mobile,dark)
        browser.close()
