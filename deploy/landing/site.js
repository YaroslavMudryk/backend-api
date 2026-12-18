// ModeSync — лендинг: перемикач теми й посилання на вебзастосунок.
;(function () {
  var root = document.documentElement
  var KEY = 'modesync-theme'

  function saved() {
    try {
      return localStorage.getItem(KEY)
    } catch (e) {
      return null
    }
  }

  function apply(theme) {
    root.setAttribute('data-theme', theme)
    var meta = document.querySelector('meta[name="theme-color"]')
    if (meta) meta.setAttribute('content', theme === 'dark' ? '#09090b' : '#2563eb')
  }

  apply(root.getAttribute('data-theme') === 'dark' ? 'dark' : 'light')

  document.querySelectorAll('.theme-toggle').forEach(function (btn) {
    btn.addEventListener('click', function () {
      var next = root.getAttribute('data-theme') === 'dark' ? 'light' : 'dark'
      apply(next)
      try {
        localStorage.setItem(KEY, next)
      } catch (e) {}
    })
  })

  // Поки людина не вибрала тему сама — слідуємо за системною.
  var mq = window.matchMedia('(prefers-color-scheme: dark)')
  var onChange = function (e) {
    if (!saved()) apply(e.matches ? 'dark' : 'light')
  }
  if (mq.addEventListener) mq.addEventListener('change', onChange)
  else if (mq.addListener) mq.addListener(onChange)

  // Вебзастосунок живе на піддомені web.<домен>. Відкрито з файлу — домену немає.
  var host = location.hostname
  var webUrl = host ? 'https://web.' + location.host : null
  document.querySelectorAll('.js-open-web').forEach(function (a) {
    if (webUrl) a.href = webUrl
    else a.title = 'Посилання з’явиться на сервері (web.<домен>)'
  })
})()
