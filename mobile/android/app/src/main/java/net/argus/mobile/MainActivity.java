package net.argus.mobile;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.net.Uri;
import android.net.http.SslError;
import android.os.Bundle;
import android.text.InputType;
import android.view.ViewGroup;
import android.webkit.FileChooserParams;
import android.webkit.SslErrorHandler;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

/**
 * Native shell around the Argus mobile dashboard (the PWA served at /mobile/).
 * Only the platform WebView is used: no AndroidX, no third-party dependency.
 */
public class MainActivity extends Activity {
    private static final int FILE_REQUEST = 41;
    private static final String PREFS = "argus";

    private SharedPreferences preferences;
    private WebView webView;
    private ValueCallback<Uri[]> fileCallback;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        preferences = getSharedPreferences(PREFS, MODE_PRIVATE);
        String server = preferences.getString("server", "");
        if (server.isEmpty()) {
            showSetup("Connect to your Argus server");
        } else {
            showWeb(server);
        }
    }

    private void showSetup(String message) {
        WebView previous = webView;
        webView = null;

        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setPadding(48, 96, 48, 48);
        layout.setBackgroundColor(Color.parseColor("#0b1220"));

        TextView title = new TextView(this);
        title.setText("Argus");
        title.setTextColor(Color.WHITE);
        title.setTextSize(28);
        layout.addView(title);

        TextView hint = new TextView(this);
        hint.setText(message + "\n\nServer URL (https://host:port)");
        hint.setTextColor(Color.parseColor("#8fa2c4"));
        hint.setPadding(0, 12, 0, 24);
        layout.addView(hint);

        EditText input = new EditText(this);
        input.setHint("https://10.0.0.5:8080");
        input.setText(preferences.getString("server", ""));
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        input.setTextColor(Color.WHITE);
        input.setHintTextColor(Color.parseColor("#5a6b86"));
        layout.addView(input);

        Button connect = new Button(this);
        connect.setText("Open dashboard");
        connect.setOnClickListener(view -> {
            String url = normalize(input.getText().toString());
            if (url.isEmpty()) {
                Toast.makeText(this, "Enter a valid URL", Toast.LENGTH_SHORT).show();
                return;
            }

            preferences.edit().putString("server", url).apply();
            showWeb(url);
        });
        layout.addView(connect);

        setContentView(layout);
        if (previous != null) {
            previous.loadUrl("about:blank");
            previous.destroy();
        }
    }

    private static String normalize(String value) {
        value = value == null ? "" : value.trim();
        if (value.isEmpty()) {
            return "";
        }

        if (!value.matches("(?i)^https?://.*")) {
            value = "https://" + value;
        }

        while (value.endsWith("/")) {
            value = value.substring(0, value.length() - 1);
        }

        try {
            Uri uri = Uri.parse(value);
            if (uri.getHost() == null) {
                return "";
            }

            return uri.getScheme() + "://" + uri.getAuthority();
        } catch (Exception exception) {
            return "";
        }
    }

    private void showWeb(String server) {
        webView = new WebView(this);
        WebSettings settings = webView.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setMediaPlaybackRequiresUserGesture(false);
        settings.setAllowFileAccess(false);
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        webView.setBackgroundColor(Color.parseColor("#0b1220"));

        webView.setWebViewClient(new WebViewClient() {
            @Override
            public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError error) {
                new AlertDialog.Builder(MainActivity.this)
                        .setTitle("Certificate problem")
                        .setMessage("The server certificate could not be verified. Continue only if you trust this server.")
                        .setPositiveButton("Continue", (dialog, which) -> handler.proceed())
                        .setNegativeButton("Cancel", (dialog, which) -> handler.cancel())
                        .setOnCancelListener(dialog -> handler.cancel())
                        .show();
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request.isForMainFrame()) {
                    Toast.makeText(MainActivity.this, "Cannot reach " + server, Toast.LENGTH_LONG).show();
                }
            }
        });

        webView.setWebChromeClient(new WebChromeClient() {
            @Override
            public boolean onShowFileChooser(WebView view, ValueCallback<Uri[]> callback, FileChooserParams params) {
                if (fileCallback != null) {
                    fileCallback.onReceiveValue(null);
                }

                fileCallback = callback;
                try {
                    startActivityForResult(params.createIntent(), FILE_REQUEST);
                    return true;
                } catch (Exception exception) {
                    fileCallback = null;
                    return false;
                }
            }
        });

        setContentView(webView, new ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT));
        webView.loadUrl(server + "/mobile/");
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode == FILE_REQUEST && fileCallback != null) {
            fileCallback.onReceiveValue(WebChromeClient.FileChooserParams.parseResult(resultCode, data));
            fileCallback = null;
            return;
        }

        super.onActivityResult(requestCode, resultCode, data);
    }

    @Override
    public void onBackPressed() {
        if (webView != null && webView.canGoBack()) {
            webView.goBack();
            return;
        }

        super.onBackPressed();
    }

    @Override
    protected void onPause() {
        if (webView != null) {
            webView.onPause();
        }

        super.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (webView != null) {
            webView.onResume();
        }
    }

    @Override
    protected void onDestroy() {
        if (webView != null) {
            webView.loadUrl("about:blank");
            webView.destroy();
            webView = null;
        }

        super.onDestroy();
    }
}
