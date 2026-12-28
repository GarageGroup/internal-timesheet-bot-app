const english = {
  title: 'Connect Yandex',
  pick: 'Open your Yandex enrollment file',
  invalid: 'This enrollment file is invalid or has expired. Ask the bot administrator for a new one.',
  unavailable: 'The connection could not be opened. Ask the bot administrator to check the enrollment session.',
  occupied: 'The sign-in port is already in use on this device. Ask the bot administrator for a new enrollment link.',
  expired: 'The enrollment session expired. Ask the bot administrator for a new one.',
  callbackAccepted: 'Sign-in received. Return to Telegram to see whether Yandex was connected.',
  callbackFailed: 'Sign-in could not be completed. Return to Telegram and try Connect Yandex again.',
  automaticFailed: 'Yandex could not be connected. Return to Telegram and try Connect Yandex again.',
};

const russian = {
  title: 'Подключить Яндекс',
  pick: 'Откройте файл для подключения Яндекса',
  invalid: 'Файл подключения недействителен или просрочен. Запросите новый у администратора бота.',
  unavailable: 'Не удалось открыть соединение. Попросите администратора бота проверить сеанс подключения.',
  occupied: 'Порт для входа уже используется на этом устройстве. Запросите у администратора бота новую ссылку.',
  expired: 'Сеанс подключения истёк. Запросите новый у администратора бота.',
  callbackAccepted: 'Вход получен. Вернитесь в Telegram, чтобы проверить подключение Яндекса.',
  callbackFailed: 'Не удалось завершить вход. Вернитесь в Telegram и попробуйте подключить Яндекс ещё раз.',
  automaticFailed: 'Не удалось подключить Яндекс. Вернитесь в Telegram и попробуйте ещё раз.',
};

module.exports = locale => locale.startsWith('ru') ? russian : english;
