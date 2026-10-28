# Skin-picker website (PHP + PDO MySQL). The site's files are mounted by docker-compose.yml.
FROM php:8.3-apache
# Production php.ini keeps PHP warnings off the page. Browsers must re-check the site's files on
# every load (cheap on localhost); otherwise an edited file can stay cached for days.
RUN docker-php-ext-install pdo_mysql \
 && mv "$PHP_INI_DIR/php.ini-production" "$PHP_INI_DIR/php.ini" \
 && a2enmod headers \
 && echo 'Header setifempty Cache-Control "no-cache"' > /etc/apache2/conf-enabled/no-cache.conf
